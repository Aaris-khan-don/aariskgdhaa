#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native capsule traversal against the actual architectural collision triangles.
    /// Uses a disposable Editor preview physics world: never enters Play, advances the
    /// authored physics scene, saves a scene, or instantiates the game bootstrap.
    /// This is a geometry gate, not an AI-navigation, art, or device-performance pass.
    /// </summary>
    public static class AarisHouseTraversalQA
    {
        // Physical rivals are larger and have stricter step/slope limits than the
        // saved player (1.78/.28/.30/46). Use one conservative shared envelope.
        const float Height = 1.80f, Radius = .31f, Step = .28f, Slope = 43f;
        const float Skin = .05f, Dt = 1f / 60f, Gravity = 21.5f, JumpHeight = .90f;
        const float WalkSpeed = 4.2f, RunSpeed = 6.5f;
        const int WorldMask = 1;
        const string WorkFolder = "/tmp/aaris-house-traversal-qa";
        const string ManifestFolder = "/tmp/aaris-world-upgrade";
        const string AssetFolder = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        static int checks, failures, houses, walkingRuns, windowJumps, clearanceSamples;
        static int terrainSamples, estimatedTerrainSamples;
        static StringBuilder report;
        static string scope, fingerprint;
        static readonly Collider[] Overlaps = new Collider[16];

        [Serializable] sealed class Receipt
        {
            public string status, unity, geometryRevision, scope, previewFingerprint, createdUtc;
            public int checks, failures, houses, walkingRuns, windowJumps, clearanceSamples;
            public int terrainSamples, estimatedTerrainSamples;
            public float capsuleHeight, capsuleRadius, stepOffset, airborneStepOffset, slopeLimit, skinWidth, jumpHeight, jumpGravity;
            public string jumpIntegration;
            public string limitations;
        }

        sealed class Fixture : IDisposable
        {
            internal readonly GameObject root, actor;
            internal readonly Transform meshTransform;
            internal readonly CharacterController capsule;
            internal readonly PhysicsScene physics;
            internal readonly Scene scene;
            internal Fixture(Scene scene, PhysicsScene physics, AarisBattleRoyaleHouseBaker.House row, Mesh mesh)
            {
                this.scene = scene; this.physics = physics;
                root = NewObject("Temporary architectural traversal fixture", scene);
                GameObject meshObject = NewObject("Actual house collision triangles", scene);
                meshObject.transform.SetParent(root.transform, false);
                meshTransform = meshObject.transform;
                if (row != null)
                {
                    float scale = row.specification.scale;
                    meshTransform.localScale = Vector3.one * scale;
                    meshTransform.rotation = row.rotation;
                    meshTransform.position = -(row.rotation * (row.specification.localOrigin * scale));
                }
                if (mesh != null) meshObject.AddComponent<MeshCollider>().sharedMesh = mesh;
                actor = NewObject("Native 1.80 metre conservative traversal capsule", scene);
                actor.transform.SetParent(root.transform, false);
                actor.layer = 2; // Static queries must not hit their own actor.
                capsule = actor.AddComponent<CharacterController>();
                capsule.height = Height; capsule.radius = Radius;
                capsule.center = Vector3.up * (Height * .5f);
                capsule.skinWidth = Skin; capsule.stepOffset = Step;
                capsule.slopeLimit = Slope; capsule.minMoveDistance = 0f;
                capsule.detectCollisions = true;
                capsule.enabled = false;
            }
            internal Vector3 World(Vector3 local) { return meshTransform.TransformPoint(local); }
            internal GameObject Pad(string name, Vector3 support, Vector3 direction, float width, float length, float centreBehind)
            {
                direction.y = 0; direction.Normalize();
                if (direction.sqrMagnitude < .5f) direction = Vector3.forward;
                GameObject pad = NewObject(name, scene);
                pad.transform.SetParent(root.transform, false);
                pad.transform.SetPositionAndRotation(support - direction * centreBehind - Vector3.up * .125f,
                    Quaternion.LookRotation(direction));
                pad.AddComponent<BoxCollider>().size = new Vector3(width, .25f, length);
                return pad;
            }
            internal bool Reset(Vector3 foot, out string reason)
            {
                capsule.enabled = false;
                capsule.stepOffset = Step;
                actor.transform.position = foot + Vector3.up * .09f;
                capsule.enabled = true;
                Physics.SyncTransforms();
                float velocity = 0;
                for (int i = 0; i < 35; i++)
                {
                    velocity -= Gravity * Dt;
                    CollisionFlags flags = Move(Vector3.up * velocity * Dt);
                    if ((flags & CollisionFlags.Below) != 0 || capsule.isGrounded)
                    {
                        if (Mathf.Abs(actor.transform.position.y - foot.y) < .21f)
                        { reason = null; return true; }
                        reason = "wrong support height: expected " + V(foot) + " actual " + V(actor.transform.position);
                        return false;
                    }
                }
                reason = "no native support at " + V(foot) + "; fell to " + V(actor.transform.position);
                return false;
            }
            internal CollisionFlags Move(Vector3 delta)
            {
                CollisionFlags flags = capsule.Move(delta);
                physics.Simulate(Dt);
                return flags;
            }
            public void Dispose() { Object.DestroyImmediate(root); }
        }

        [MenuItem("Aaris/CI/Verify native house doors stairs and window jumps")]
        public static void Run()
        {
            checks = failures = houses = walkingRuns = windowJumps = clearanceSamples = 0;
            terrainSamples = estimatedTerrainSamples = 0;
            report = new StringBuilder();
            scope = "not_started"; fingerprint = "";
            Scene scene = default(Scene);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                report.AppendLine("UNITY=" + Application.unityVersion);
                report.AppendLine("CAPSULE height=1.80 radius=.31 ground-step=.28 airborne-step=0 slope=43 skin=.05; full-radius static clearance");
                report.AppendLine("PROFILE=physical-rival movement envelope; player held jump=.90 gravity=21.5 with trapezoidal integration for geometry only; no AI jump/vault behavior implied");
                AarisBattleRoyaleHouseBaker.House[] rows = LoadRows(out bool savedMeshes);
                scene = EditorSceneManager.NewPreviewScene();
                PhysicsScene physics = scene.GetPhysicsScene();
                bool isolated = physics.IsValid() && !physics.Equals(Physics.defaultPhysicsScene);
                Check(isolated, "isolated-native-preview-physics-scene");
                if (!isolated) throw new InvalidOperationException("PREVIEW_PHYSICS_NOT_ISOLATED");
                if (!CheckNativeController(scene, physics))
                    throw new InvalidOperationException("NATIVE_CHARACTER_CONTROLLER_CONTROL_FAILED");
                foreach (AarisBattleRoyaleHouseBaker.House row in rows)
                {
                    houses++;
                    try { CheckHouse(scene, physics, row, savedMeshes); }
                    catch (Exception error) { Check(false, row.name + " fixture exception: " + error); }
                }
            }
            catch (Exception error) { Check(false, "QA_EXCEPTION " + error); }
            finally
            {
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                WriteReceipt();
            }
            if (failures != 0) throw new InvalidOperationException("AARIS_HOUSE_TRAVERSAL_QA_FAILED failures=" + failures + "; " + WorkFolder + "/report.txt");
            Debug.Log("AARIS_HOUSE_TRAVERSAL_QA_PASSED houses=" + houses + " checks=" + checks + " scope=" + scope);
        }

        public static void RunBatch()
        {
            try { Run(); EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }

        static AarisBattleRoyaleHouseBaker.House[] LoadRows(out bool savedMeshes)
        {
            savedMeshes = false;
            string apply = ManifestFolder + "/house-apply-receipt.json";
            string preview = ManifestFolder + "/house-preview.json";
            foreach (string path in new[] { apply, preview })
            {
                if (!File.Exists(path)) continue;
                var manifest = JsonUtility.FromJson<AarisBattleRoyaleHouseBaker.Manifest>(File.ReadAllText(path));
                if (manifest == null || manifest.houses == null || manifest.houses.Length != 83 ||
                    manifest.revision != AarisBattleRoyaleHouseGeometry.Revision ||
                    string.IsNullOrEmpty(manifest.previewFingerprint) || manifest.previewFingerprint.Length < 12)
                    throw new InvalidOperationException("Invalid 83-house manifest: " + path);
                if (path == apply && (manifest.status == null || !manifest.status.StartsWith("authored", StringComparison.Ordinal)))
                    continue;
                savedMeshes = path == apply;
                fingerprint = manifest.previewFingerprint;
                scope = savedMeshes ? "83_saved_collision_meshes_isolated_native_physics" : "83_preview_specifications_native_physics";
                report.AppendLine("INPUT=" + path + "\nFINGERPRINT=" + fingerprint);
                return manifest.houses;
            }
            // This fallback is explicitly recipe coverage, never an 83-placement pass.
            scope = "16_representative_recipes_only_no_saved_scene_proof";
            var rows = new List<AarisBattleRoyaleHouseBaker.House>();
            for (int style = 0; style < 8; style++)
            for (int size = 0; size < 2; size++)
            {
                float scale = size == 0 ? 1.12f : 1f;
                bool exterior = style == 0 || style == 5;
                rows.Add(new AarisBattleRoyaleHouseBaker.House {
                    name = "recipe_" + AarisBattleRoyaleHouseGeometry.Styles[style] + "_" + size,
                    style = AarisBattleRoyaleHouseGeometry.Styles[style], floors = style >= 5 ? 2 : 1,
                    rotation = Quaternion.Euler(0, size == 0 ? 37f : 123f, 0), scale = Vector3.one * scale,
                    specification = new AarisBattleRoyaleHouseGeometry.Specification {
                        style = style, width = size == 0 ? (exterior ? 8.4f : 7.3f) : 20.9f,
                        depth = size == 0 ? 10.1f : 16.4f, scale = scale,
                        localOrigin = new Vector3(.13f, -.42f, .27f),
                        frontGround = size == 0 ? -.15f : .15f, backGround = size == 0 ? .12f : -.12f,
                        stairGround = size == 0 ? -.32f : .25f
                    }
                });
            }
            return rows.ToArray();
        }

        static bool CheckNativeController(Scene scene, PhysicsScene physics)
        {
            using (var f = new Fixture(scene, physics, null, null))
            {
                f.Pad("Calibration floor", Vector3.zero, Vector3.forward, 8f, 8f, 0f);
                GameObject wall = NewObject("Calibration solid wall", scene);
                wall.transform.SetParent(f.root.transform, false);
                wall.transform.position = new Vector3(1.4f, 1.1f, 0);
                wall.AddComponent<BoxCollider>().size = new Vector3(.2f, 2.2f, 4f);
                Physics.SyncTransforms();
                bool grounded = f.Reset(Vector3.zero, out string reason);
                for (int i = 0; i < 60; i++) f.Move(new Vector3(3f, -2f, 0) * Dt);
                bool blocked = f.actor.transform.position.x > .8f && f.actor.transform.position.x < 1.12f &&
                    Mathf.Abs(f.actor.transform.position.y) < .15f;
                Check(grounded && blocked, "native-controller-control-floor-and-solid-wall" + (reason == null ? "" : ": " + reason));
                return grounded && blocked;
            }
        }

        static void CheckHouse(Scene scene, PhysicsScene physics, AarisBattleRoyaleHouseBaker.House row, bool savedMeshes)
        {
            AarisBattleRoyaleHouseGeometry.Result geometry = null;
            try
            {
                Mesh mesh;
                AarisBattleRoyaleHouseGeometry.TraversalRoute[] routes;
                AarisBattleRoyaleHouseGeometry.Aperture[] apertures;
                if (savedMeshes)
                {
                    string path = AssetFolder + "/Geometry_" + fingerprint.Substring(0, 12) + "/" + row.style + "_" + row.geometryKey + "_Collision.asset";
                    mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    if (mesh == null) throw new InvalidOperationException("Missing saved collision mesh: " + path);
                    routes = row.traversalRoutes; apertures = row.apertures;
                }
                else
                {
                    geometry = AarisBattleRoyaleHouseGeometry.Build(row.specification);
                    mesh = geometry.collision; routes = geometry.traversalRoutes; apertures = geometry.apertures;
                }
                if (routes == null || routes.Length < 2 || apertures == null)
                    throw new InvalidOperationException("Missing authored route/aperture metadata");
                using (var f = new Fixture(scene, physics, row, mesh))
                {
                    foreach (var route in routes)
                    {
                        if (route.points == null || route.points.Length < 2) throw new InvalidOperationException("Empty route " + route.kind);
                        if (route.kind == "front_entry" || route.kind == "back_entry" ||
                            route.kind == "exterior_stairs" || route.kind == "roof_stairs")
                        {
                            Vector3 start = f.World(route.points[0]), next = f.World(route.points[1]);
                            f.Pad("Exterior ground approach only: " + route.kind, start, next - start,
                                Mathf.Max(2.3f, route.clearWidth * row.specification.scale), 1.8f, .7f);
                        }
                    }
                    Physics.SyncTransforms();
                    foreach (var route in routes)
                    {
                        Vector3[] points = ToWorld(f, route.points);
                        string name = row.name + "/" + route.kind;
                        CheckClearance(f, points, name, .30f);
                        CheckWalk(f, points, name + "/up-or-entry", WalkSpeed);
                        Array.Reverse(points);
                        CheckWalk(f, points, name + "/down-or-exit", RunSpeed);
                    }
                    int window = 0, passage = 0;
                    foreach (var aperture in apertures)
                    {
                        if (aperture.kind == "window") CheckWindow(f, row, aperture, window++);
                        else if (aperture.kind == "balcony_exit" || aperture.kind == "interior_passage")
                            CheckPassage(f, aperture, row.name + "/" + aperture.kind + "_" + passage++);
                    }
                    Check(window > 0, row.name + "/has-tested-open-windows");
                }
            }
            finally { if (geometry != null) AarisBattleRoyaleHouseGeometry.Destroy(geometry); }
        }

        static void CheckClearance(Fixture f, Vector3[] points, string label, float shoulderOffset)
        {
            f.capsule.enabled = false;
            Physics.SyncTransforms();
            string problem = null;
            for (int segment = 1; segment < points.Length && problem == null; segment++)
            {
                Vector3 delta = points[segment] - points[segment - 1];
                Vector3 side = Vector3.Cross(Vector3.up, delta).normalized;
                int samples = Mathf.Max(1, Mathf.CeilToInt(delta.magnitude / .15f));
                for (int sample = 0; sample <= samples && problem == null; sample++)
                for (int lane = -1; lane <= 1; lane++)
                {
                    Vector3 foot = Vector3.Lerp(points[segment - 1], points[segment], sample / (float)samples) + side * (lane * shoulderOffset);
                    clearanceSamples++;
                    if (!CapsuleClear(f, foot, .09f)) { problem = "capsule/headroom obstruction at " + V(foot); break; }
                    bool hit = f.physics.Raycast(foot + Vector3.up * .55f, Vector3.down, out RaycastHit support, .85f, WorldMask, QueryTriggerInteraction.Ignore);
                    if (!hit ||
                        Mathf.Abs(support.point.y - foot.y) > .18f || support.normal.y < Mathf.Cos(Slope * Mathf.Deg2Rad))
                    {
                        string cause = !hit ? "missing" : Mathf.Abs(support.point.y - foot.y) > .18f ? "wrong-height" : "steep";
                        problem = cause + " support at " + V(foot) + ": " + SupportHit(hit, support, foot.y);
                        DiagnoseSupport(f, foot, label, segment, sample, lane, hit, support);
                        break;
                    }
                }
            }
            Check(problem == null, label + "/full-capsule-centre-and-shoulders" + (problem == null ? "" : ": " + problem));
        }

        static string SupportHit(bool hit, RaycastHit support, float expectedY)
        {
            if (!hit) return "no-hit within original .85m ray";
            return "point=" + V(support.point) + " deltaY=" + (support.point.y-expectedY).ToString("F6", CultureInfo.InvariantCulture) +
                " normal=" + support.normal.ToString("F6") + " distance=" + support.distance.ToString("F6", CultureInfo.InvariantCulture) +
                " triangle=" + support.triangleIndex + " collider=" + (support.collider != null ? support.collider.name : "null");
        }

        static void DiagnoseSupport(Fixture f, Vector3 foot, string label, int segment, int sample, int lane, bool hit, RaycastHit support)
        {
            // Failure-only evidence, never an alternate pass path. Probe both sides
            // of an exact mesh boundary before changing geometry or the validator.
            report.AppendLine("DIAGNOSTIC_SUPPORT " + label + " segment=" + segment + " sample=" + sample + " lane=" + lane +
                " world=" + foot.ToString("F6") + " meshLocal=" + f.meshTransform.InverseTransformPoint(foot).ToString("F6") +
                " queriesHitBackfaces=" + Physics.queriesHitBackfaces + " centre=" + SupportHit(hit,support,foot.y));
            foreach (float radius in new[] { .002f, .020f })
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (x == 0 && z == 0) continue;
                        Vector3 offset = new Vector3(x * radius,0,z * radius);
                        bool nearbyHit = f.physics.Raycast(foot + offset + Vector3.up * .55f, Vector3.down,
                            out RaycastHit nearby, .85f, WorldMask, QueryTriggerInteraction.Ignore);
                        report.AppendLine("DIAGNOSTIC_SUPPORT_NEIGHBOUR offset=" + offset.ToString("F6") + " " + SupportHit(nearbyHit,nearby,foot.y));
                    }
        }

        static bool CapsuleClear(Fixture f, Vector3 foot, float soleLift)
        {
            // Static clearance uses the entire body, without skin shrinkage.
            // Lift only the sole for support contact; preserve full head height.
            float radius = Radius;
            Vector3 bottom = foot + Vector3.up * (radius + soleLift);
            Vector3 top = foot + Vector3.up * (Height - radius);
            return f.physics.OverlapCapsule(bottom, top, radius, Overlaps, WorldMask, QueryTriggerInteraction.Ignore) == 0;
        }

        static void CheckWalk(Fixture f, Vector3[] points, string label, float speed)
        {
            walkingRuns++;
            if (!f.Reset(points[0], out string problem)) { Check(false, label + ": " + problem); return; }
            float vertical = -2f;
            for (int segment = 1; segment < points.Length && problem == null; segment++)
            {
                Vector3 target = points[segment];
                float length = Horizontal(target - f.actor.transform.position).magnitude;
                int frames = Mathf.CeilToInt((length / speed + 1.5f) / Dt);
                float best = float.MaxValue; int stalled = 0;
                bool reached = false;
                for (int frame = 0; frame < frames; frame++)
                {
                    Vector3 delta = Horizontal(target - f.actor.transform.position);
                    float distance = delta.magnitude;
                    if (distance < .055f) { reached = true; break; }
                    if (distance < best - .002f) { best = distance; stalled = 0; } else stalled++;
                    if (stalled > 36) { problem = "stalled at " + V(f.actor.transform.position) + " toward " + V(target); break; }
                    vertical = f.capsule.isGrounded ? -2f : Mathf.Max(vertical - Gravity * Dt, -25f);
                    CollisionFlags flags = f.Move(delta.normalized * Mathf.Min(speed * Dt, distance) + Vector3.up * vertical * Dt);
                    if ((flags & CollisionFlags.Above) != 0) { problem = "head collision at " + V(f.actor.transform.position); break; }
                    if (f.actor.transform.position.y < Mathf.Min(target.y, points[segment - 1].y) - .5f)
                    { problem = "fell below route at " + V(f.actor.transform.position); break; }
                }
                if (problem != null) break;
                if (!reached) { problem = "could not reach route point " + V(target); break; }
                // Gravity alone settles a descending capsule; target Y never lifts or teleports it.
                for (int settle = 0; settle < 25; settle++)
                {
                    vertical = f.capsule.isGrounded ? -2f : Mathf.Max(vertical - Gravity * Dt, -25f);
                    f.Move(Vector3.up * vertical * Dt);
                    if (f.capsule.isGrounded) break;
                }
                if (!f.capsule.isGrounded || Mathf.Abs(f.actor.transform.position.y - target.y) > .21f)
                    problem = "route endpoint has no expected support: " + V(target) + "; actual " + V(f.actor.transform.position);
            }
            Check(problem == null, label + " speed=" + speed.ToString("F1", CultureInfo.InvariantCulture) + (problem == null ? "" : ": " + problem));
        }

        static void CheckPassage(Fixture f, AarisBattleRoyaleHouseGeometry.Aperture aperture, string label)
        {
            Vector3 centre = f.World(aperture.center);
            Vector3 size = aperture.size * f.meshTransform.lossyScale.x;
            Vector3 normal = f.meshTransform.TransformDirection(aperture.rotation * Vector3.forward).normalized;
            Vector3 foot = centre - Vector3.up * (size.y * .5f);
            float outside = aperture.kind == "balcony_exit" ? .65f : .85f;
            // Balcony normals point from the balcony into the room.
            Vector3[] points = { foot + normal * .85f, foot - normal * outside };
            CheckClearance(f, points, label, .30f);
            CheckWalk(f, points, label + "/forward", WalkSpeed);
            Array.Reverse(points);
            CheckWalk(f, points, label + "/reverse", WalkSpeed);
        }

        static void CheckWindow(Fixture f, AarisBattleRoyaleHouseBaker.House row,
            AarisBattleRoyaleHouseGeometry.Aperture aperture, int index)
        {
            string label = row.name + "/window_" + index;
            f.capsule.enabled = false;
            Vector3 centre = f.World(aperture.center);
            float scale = row.specification.scale;
            Vector3 size = aperture.size * scale;
            Vector3 inward = f.meshTransform.TransformDirection(aperture.rotation * Vector3.forward).normalized;
            float cx = row.specification.style == 0 || row.specification.style == 5 ? -.96f : 0f;
            Vector3 roomCentre = row.rotation * new Vector3(cx, 0, 0);
            if (Vector3.Dot(inward, roomCentre - centre) < 0) inward = -inward;
            float floorY = centre.y - size.y * .5f - AarisBattleRoyaleHouseGeometry.WindowSill;
            Vector3 inside = centre + inward * 1.18f; inside.y = floorY;
            Physics.SyncTransforms();
            bool launchSupport = f.physics.Raycast(inside + Vector3.up * .7f, Vector3.down, out RaycastHit support,
                1.05f, WorldMask, QueryTriggerInteraction.Ignore) && Mathf.Abs(support.point.y - floorY) < .19f;
            Check(launchSupport, label + "/native-interior-launch-floor" + (launchSupport ? "" : " at " + V(inside)));
            if (!launchSupport) return;
            inside.y = support.point.y;
            Vector3 atApex = centre; atApex.y = floorY + JumpHeight;
            Check(CapsuleClear(f, atApex, 0f), label + "/full-standing-capsule-at-jump-apex");
            Vector3 outside = centre - inward * 1.18f;
            outside.y = OutsideGround(row, f, outside);
            GameObject pad = f.Pad("Sampled window exterior landing only", outside, inward, 2.6f, 2.4f, .45f);
            try
            {
                Physics.SyncTransforms();
                CheckJump(f, inside, -inward, centre, label + "/outward");
                // An upper-storey exit does not advertise an impossible ground-to-storey jump.
                if (floorY < .5f) CheckJump(f, outside, inward, centre, label + "/inward");
            }
            finally { Object.DestroyImmediate(pad); }
        }

        static void CheckJump(Fixture f, Vector3 start, Vector3 direction, Vector3 openingCentre, string label)
        {
            windowJumps++;
            if (!f.Reset(start, out string problem)) { Check(false, label + ": " + problem); return; }
            float vertical = Mathf.Sqrt(2f * Gravity * JumpHeight), travel = 0f;
            // Match the player's airborne policy. A nonzero step offset can let
            // PhysX climb the sill during a jump and falsely certify an aperture.
            f.capsule.stepOffset = 0f;
            float launchFoot = f.actor.transform.position.y;
            bool crossed = false, landed = false; float maximumFoot = launchFoot;
            for (int frame = 0; frame < 210; frame++)
            {
                Vector3 before = f.actor.transform.position;
                float desired = Mathf.Min(WalkSpeed * Dt, Mathf.Max(0, 2.36f - travel));
                // The live player averages velocities before and after gravity.
                // Start-velocity Euler grants about 5 cm extra apex at 60 Hz.
                float previousVertical = vertical;
                vertical = Mathf.Max(vertical - Gravity * Dt, -40f);
                float verticalDisplacement = (previousVertical + vertical) * .5f * Dt;
                CollisionFlags flags = f.Move(direction * desired + Vector3.up * verticalDisplacement);
                Vector3 after = f.actor.transform.position;
                travel += Mathf.Max(0, Vector3.Dot(after - before, direction));
                maximumFoot = Mathf.Max(maximumFoot, after.y);
                if ((flags & CollisionFlags.Above) != 0) { problem = "jump hit lintel/ceiling at " + V(after); break; }
                if (maximumFoot - launchFoot > JumpHeight + .025f)
                { problem = "native jump exceeded the held-jump apex budget at " + V(after); break; }
                if (Vector3.Dot(after - openingCentre, direction) > Radius + .18f) crossed = true;
                if (frame > 12 && vertical < 0 && (f.capsule.isGrounded || (flags & CollisionFlags.Below) != 0))
                {
                    // Restore stair climbing only after a real descending contact.
                    f.capsule.stepOffset = Step;
                    if (crossed) { landed = true; break; }
                    problem = "landed before clearing opening at " + V(after); break;
                }
                if (after.y < -5f) { problem = "no exterior/interior landing after crossing"; break; }
            }
            if (problem == null && (!crossed || !landed)) problem = "jump did not cross and land; travel=" + travel.ToString("F3", CultureInfo.InvariantCulture);
            Check(problem == null, label + " rise-from-native-takeoff=" + (maximumFoot - launchFoot).ToString("F3", CultureInfo.InvariantCulture) + (problem == null ? "" : ": " + problem));
        }

        static float OutsideGround(AarisBattleRoyaleHouseBaker.House row, Fixture f, Vector3 fixturePoint)
        {
            Vector3 local = f.meshTransform.InverseTransformPoint(fixturePoint);
            Vector3 source = row.position + row.rotation * Vector3.Scale(local, row.scale);
            Vector3 sourceFloor = row.position + row.rotation * Vector3.Scale(row.specification.localOrigin, row.scale);
            if (!scope.StartsWith("16_", StringComparison.Ordinal))
                foreach (Terrain terrain in Terrain.activeTerrains)
                {
                    if (terrain == null || terrain.terrainData == null) continue;
                    Vector3 p = terrain.transform.position, size = terrain.terrainData.size;
                    if (source.x < p.x || source.x > p.x + size.x || source.z < p.z || source.z > p.z + size.z) continue;
                    terrainSamples++;
                    return terrain.SampleHeight(source) + p.y - sourceFloor.y;
                }
            estimatedTerrainSamples++;
            float z = (local.z - row.specification.localOrigin.z) * row.specification.scale;
            return Mathf.Lerp(row.specification.frontGround, row.specification.backGround,
                Mathf.InverseLerp(-row.specification.depth * .5f, row.specification.depth * .5f, z));
        }

        static Vector3[] ToWorld(Fixture f, Vector3[] local)
        {
            var result = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++) result[i] = f.World(local[i]);
            return result;
        }
        static Vector3 Horizontal(Vector3 value) { value.y = 0; return value; }
        static GameObject NewObject(string name, Scene scene)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(go, scene);
            return go;
        }
        static string V(Vector3 value) { return value.ToString("F3"); }
        static void Check(bool passed, string label)
        {
            checks++; if (!passed) failures++;
            report.AppendLine((passed ? "PASS " : "FAIL ") + label);
        }
        static void WriteReceipt()
        {
            string limitation = "Isolated native geometry and CharacterController movement using the larger physical-rival envelope and the player's held-jump profile, zero airborne step offset, and trapezoidal gravity integration. Window jumps test capsule geometry only; AI vault behavior requires separate runtime QA. Exterior terrain is represented by small sampled/estimated approach pads, not full TerrainCollider or vegetation/road neighbours. No AI route, mobile FPS, visual, runtime streaming, or saved scene identity approval.";
            var receipt = new Receipt {
                status = failures == 0 ? "passed" : "failed", unity = Application.unityVersion,
                geometryRevision = AarisBattleRoyaleHouseGeometry.Revision, scope = scope,
                previewFingerprint = fingerprint, createdUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                checks = checks, failures = failures, houses = houses, walkingRuns = walkingRuns,
                windowJumps = windowJumps, clearanceSamples = clearanceSamples,
                terrainSamples = terrainSamples, estimatedTerrainSamples = estimatedTerrainSamples,
                capsuleHeight = Height, capsuleRadius = Radius, stepOffset = Step, airborneStepOffset = 0f,
                slopeLimit = Slope, skinWidth = Skin, jumpHeight = JumpHeight, jumpGravity = Gravity,
                jumpIntegration = "trapezoidal", limitations = limitation
            };
            report.AppendLine("SCOPE=" + scope);
            report.AppendLine("LIMITATIONS=" + limitation);
            report.AppendLine("CHECKS=" + checks + " FAILURES=" + failures + " HOUSES=" + houses + " WALK_RUNS=" + walkingRuns + " WINDOW_JUMPS=" + windowJumps + " CLEARANCE_SAMPLES=" + clearanceSamples);
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            Directory.CreateDirectory(WorkFolder);
            File.WriteAllText(WorkFolder + "/report.txt", report.ToString());
            File.WriteAllText(WorkFolder + "/report.json", JsonUtility.ToJson(receipt, true));
        }
    }
}
#endif
