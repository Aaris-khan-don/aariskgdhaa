#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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
    // Actual index methods and native collision in a disposable preview scene.
    // No saved scene, TerrainData, material or gameplay asset is modified.
    public static class AarisAirborneColliderStreamingQA
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly MethodInfo UpdateIndex = typeof(AarisNearbyColliders).GetMethod("Update", Hidden);
        private static readonly MethodInfo FixedIndex = typeof(AarisNearbyColliders).GetMethod("FixedUpdate", Hidden);
        private static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, Hidden).SetValue(target, value);
        private static T Get<T>(object target, string field) =>
            (T)target.GetType().GetField(field, Hidden).GetValue(target);

        [MenuItem("Aaris/CI/Verify airborne collider streaming")]
        public static void Run()
        {
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            Scene scene = default;
            int checks = 0;
            bool passed = false;
            void Check(bool ok, string label)
            {
                checks++;
                report.AppendLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) throw new InvalidOperationException(label);
            }
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                scene = EditorSceneManager.NewPreviewScene();
                PhysicsScene physics = scene.GetPhysicsScene();
                Check(physics.IsValid() && !physics.Equals(Physics.defaultPhysicsScene),
                    "isolated-native-physics-scene");

                using (var fixture = new Fixture(scene))
                {
                    int before = fixture.Queries;
                    for (int i = 0; i < 60; i++)
                    {
                        fixture.Player.position = new Vector3(i * 4f, 500f, 0f);
                        UpdateIndex.Invoke(fixture.Index, null);
                    }
                    Check(fixture.Queries == before && !fixture.Ground.enabled && !fixture.Roof.enabled,
                        "high-freefall-crosses-ground-cells-without-native-collider-churn");
                    Set(fixture.Drop, "phase", AarisOfflineDrop.DropPhase.Gliding);
                    UpdateIndex.Invoke(fixture.Index, null);
                    Check(fixture.Queries == before, "early-high-canopy-keeps-ground-streaming-deferred");
                    // Same XZ and a future periodic deadline: only the pending
                    // aerial transition can restore this floor in this frame.
                    fixture.Player.position = new Vector3(0f, 190f, 0f);
                    Set(fixture.Index, "lastPosition", new Vector3(0f, 500f, 0f));
                    Set(fixture.Drop, "sampledGroundClearance", 190f);
                    UpdateIndex.Invoke(fixture.Index, null);
                    Check(fixture.Queries == before + 1 && fixture.Ground.enabled && !fixture.AuthoredOff.enabled,
                        "vertical-only-approach-restores-floor-before-next-drop-move");
                    Check(fixture.ReachesFloor(0f), "native-capsule-lands-on-restored-ground");
                }

                using (var fixture = new Fixture(scene))
                {
                    UpdateIndex.Invoke(fixture.Index, null);
                    fixture.Player.position = new Vector3(400f, 325f, 0f);
                    Set(fixture.Index, "lastPosition", new Vector3(400f, 500f, 0f));
                    // Terrain-only telemetry still says >200m, but the
                    // disabled roof stands at 250m in world coordinates.
                    Set(fixture.Drop, "sampledGroundClearance", 325f);
                    UpdateIndex.Invoke(fixture.Index, null);
                    Check(fixture.Roof.enabled && fixture.Queries == 1,
                        "cached-world-ceiling-protects-tall-roof-despite-terrain-only-altitude");
                    Physics.SyncTransforms();
                    var probe = typeof(AarisOfflineDrop).GetMethod("LandingProbeLength",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    foreach (float speed in new[] { 3f, 9.5f, 18f })
                    {
                        object[] args = { -speed, 0f };
                        float length = (float)probe.Invoke(null, args);
                        float prepareHeight = (float)args[1];
                        float clearance = .48f + speed * .14f - .05f;
                        Vector3 start = fixture.Roof.bounds.center;
                        start.y = fixture.Roof.bounds.max.y + clearance + .75f;
                        Check(clearance < prepareHeight && clearance > .48f &&
                            physics.Raycast(start, Vector3.down, out RaycastHit hit, length) &&
                            hit.collider == fixture.Roof &&
                            Mathf.Abs(hit.distance - .75f - clearance) < .001f,
                            "roof-detected-before-contact-at-" + speed);
                        Check(!physics.Raycast(start + Vector3.up * .1f, Vector3.down, out _, length),
                            "roof-probe-stays-bounded-at-" + speed);
                    }
                    Check(fixture.ReachesFloor(250f), "native-capsule-lands-on-raised-roof");
                }

                foreach (float missing in new[] { float.PositiveInfinity, float.NaN })
                {
                    using (var fixture = new Fixture(scene))
                    {
                        UpdateIndex.Invoke(fixture.Index, null);
                        Set(fixture.Drop, "sampledGroundClearance", missing);
                        UpdateIndex.Invoke(fixture.Index, null);
                        Check(fixture.Queries == 1 && fixture.Ground.enabled,
                            "missing-altitude-resumes-normal-physics-" + missing);
                    }
                }

                using (var fixture = new Fixture(scene))
                {
                    UpdateIndex.Invoke(fixture.Index, null);
                    fixture.Player.position = new Vector3(400f, 255f, 0f);
                    fixture.Index.RefreshNow();
                    Check(fixture.Roof.enabled && fixture.Queries == 1 && !fixture.AuthoredOff.enabled,
                        "explicit-teleport-refresh-bypasses-airborne-deferral");
                }

                using (var fixture = new Fixture(scene))
                {
                    fixture.Player.position = new Vector3(-300f, 600f, 0f);
                    UpdateIndex.Invoke(fixture.Index, null);
                    var carObject = fixture.Create("Native support-pinned car");
                    carObject.transform.position = new Vector3(400f, 250.72f, 0f);
                    var car = carObject.AddComponent<AarisVehicleMotor>();
                    car.Configure("QA", 20f, 1250f);
                    FixedIndex.Invoke(fixture.Index, null);
                    Check(fixture.Roof.enabled && !fixture.Ground.enabled && !fixture.AuthoredOff.enabled,
                        "vehicle-fixed-step-still-acquires-independent-bridge-support");
                    Physics.SyncTransforms();
                    Rigidbody body = carObject.GetComponent<Rigidbody>();
                    for (int i = 0; i < 100; i++)
                    {
                        FixedIndex.Invoke(fixture.Index, null);
                        physics.Simulate(.02f);
                    }
                    Check(body.position.y > 250f && body.position.y < 253f,
                        "native-car-remains-on-bridge-during-player-high-flight");
                }

                using (var fixture = new Fixture(scene))
                {
                    fixture.Player.position = new Vector3(400f, 650f, 0f);
                    Set(fixture.Index, "lastPosition", fixture.Player.position);
                    Set(fixture.Drop, "sampledGroundClearance", 650f);
                    UpdateIndex.Invoke(fixture.Index, null);
                    var building = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    SceneManager.MoveGameObjectToScene(building, scene);
                    building.transform.SetParent(fixture.Root.transform, false);
                    building.transform.position = new Vector3(400f, 599f, 0f);
                    building.transform.localScale = new Vector3(20f, 2f, 20f);
                    Object.DestroyImmediate(building.GetComponent<BoxCollider>());
                    var collider = building.AddComponent<MeshCollider>();
                    collider.sharedMesh = building.GetComponent<MeshFilter>().sharedMesh;
                    building.AddComponent<AarisArchitecturalCover>().SetShapes(new[] {
                        new AarisArchitecturalCover.BoxShape(Vector3.zero, Vector3.one, Quaternion.identity)
                    });
                    Check(fixture.Index.RegisterRuntimeArchitecture(collider),
                        "new-runtime-architecture-joins-real-streaming-index");
                    int slot = Get<int>(fixture.Index, "runtimeArchitectureCursor") - 1;
                    collider.enabled = false;
                    Get<bool[]>(fixture.Index, "disabledByStreaming")[slot] = true;
                    UpdateIndex.Invoke(fixture.Index, null);
                    Check(Get<float>(fixture.Index, "highestStreamedObstacleY") >= 600f && collider.enabled,
                        "runtime-architecture-raises-safety-ceiling-before-next-descent-frame");
                }
                if (Application.isBatchMode)
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                    scene = default;
                    CheckShoreRecovery(Check);
                }
                passed = true;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR=" + error);
                throw;
            }
            finally
            {
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                report.AppendLine("CHECKS=" + checks);
                report.AppendLine("RESULT=" + (passed ? "PASS" : "FAIL"));
                string path = Path.Combine(Path.GetTempPath(), "aaris-airborne-collider-qa.txt");
                File.WriteAllText(path, report.ToString());
                if (passed) Debug.Log("AARIS_AIRBORNE_COLLIDER_QA_PASS checks=" + checks);
            }
        }

        private static void CheckShoreRecovery(Action<bool, string> check)
        {
            // Production recovery uses default PhysX. The dedicated test batch
            // can replace its startup scene with an unsaved empty scene.
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(64f, 16f, 64f) };
            try
            {
                var water = new Vector3(625f, -40f, 650f);
                var nearest = new Vector3(633f, 0f, 650f);
                using var fixture = new Fixture(scene, nearest);
                GameObject shore = Terrain.CreateTerrainGameObject(data);
                SceneManager.MoveGameObjectToScene(shore, scene);
                shore.transform.SetParent(fixture.Root.transform, false);
                shore.transform.position = new Vector3(630f, 0f, 618f);
                var tiles = typeof(AarisOfflineDrop).GetField("flightTerrains", Hidden);
                Type tileType = tiles.FieldType.GetElementType();
                object tile = Activator.CreateInstance(tileType);
                BindingFlags fields = Hidden | BindingFlags.Public;
                tileType.GetField("terrain", fields).SetValue(tile, shore.GetComponent<Terrain>());
                tileType.GetField("origin", fields).SetValue(tile, shore.transform.position);
                tileType.GetField("size", fields).SetValue(tile, data.size);
                Array terrainTiles = Array.CreateInstance(tileType, 1);
                terrainTiles.SetValue(tile, 0);
                tiles.SetValue(fixture.Drop, terrainTiles);

                var capsule = fixture.Player.GetComponent<CharacterController>();
                capsule.enabled = false;
                Set(fixture.Drop, "capsule", capsule);
                var motor = fixture.Player.GetComponent<AarisThirdPersonPlayer>();
                Set(motor, "nearbyColliders", fixture.Index);
                var find = typeof(AarisOfflineDrop).GetMethod("TryFindNearbyShore", Hidden);
                object[] args = { water, Vector3.zero };

                Physics.SyncTransforms();
                check((bool)find.Invoke(fixture.Drop, args) &&
                    Mathf.Abs(((Vector3)args[1]).x - nearest.x) < .01f &&
                    Mathf.Abs(((Vector3)args[1]).z - nearest.z) < .01f,
                    "unobstructed-ocean-recovery-uses-nearest-shore");

                fixture.Roof.enabled = true;
                Physics.SyncTransforms();
                check((bool)find.Invoke(fixture.Drop, args) &&
                    Vector3.Distance((Vector3)args[1], nearest) > 2f,
                    "live-shore-wall-diverts-recovery");
                Vector3 clearSite = (Vector3)args[1];

                fixture.Roof.enabled = false;
                Physics.SyncTransforms();
                Set(fixture.Drop, "footMotor", motor);
                var inactive = typeof(AarisNearbyColliders).GetMethod("HasPotentialInactiveObstacle", Hidden);
                check((bool)inactive.Invoke(fixture.Index, new object[] { nearest + Vector3.up,
                    new Vector3(.3f, .9f, .3f), Quaternion.identity, false }),
                    "shore-wall-is-in-the-inactive-streaming-index");
                check((bool)find.Invoke(fixture.Drop, args) &&
                    Vector3.Distance((Vector3)args[1], clearSite) < .01f,
                    "streamed-shore-wall-diverts-to-the-same-clear-site");
                check(!fixture.Roof.enabled, "shore-probe-does-not-activate-streamed-wall");
                CheckTerrainLanding(check, fixture, shore, data, nearest, find, args);
            }
            finally
            {
                Object.DestroyImmediate(data);
            }
        }

        private static void CheckTerrainLanding(Action<bool, string> check, Fixture fixture,
            GameObject shore, TerrainData data, Vector3 point, MethodInfo find, object[] args)
        {
            Set(fixture.Drop, "footMotor", null);
            var correction = typeof(AarisOfflineDrop).GetMethod("TryNativeTerrainTouchdown", Hidden);
            fixture.Player.position = point + Vector3.up * .10f;
            Vector3 before = point + Vector3.up * .25f;
            var tile = shore.GetComponent<TerrainCollider>();
            var ray = new Ray(point + Vector3.up * 2f, Vector3.down);
            const int holeX = 1, holeZ = 15; // (633, 650) is on the Z seam.
            data.SetHoles(holeX, holeZ, new bool[,] { { false }, { false } });
            Physics.SyncTransforms();
            check(data.IsHole(holeX, holeZ) && !tile.Raycast(ray, out _, 3f),
                "heightfield-hole-has-no-native-floor");
            var clamp = typeof(AarisOfflineDrop).GetMethod("ClampCameraAboveTerrain", Hidden);
            Vector3 camera = point - Vector3.up * 2f;
            check((Vector3)clamp.Invoke(fixture.Drop, new object[] { camera }) == camera,
                "aerial-camera-does-not-snap-up-through-terrain-hole");
            Vector3 adjacent = camera + Vector3.right * 3f;
            var clamped = (Vector3)clamp.Invoke(fixture.Drop, new object[] { adjacent });
            check(Mathf.Abs(clamped.y - .8f) < .001f &&
                clamped.x == adjacent.x && clamped.z == adjacent.z,
                "aerial-camera-still-clears-adjacent-solid-terrain");
            var floor = new GameObject("Native floor under terrain opening");
            SceneManager.MoveGameObjectToScene(floor, fixture.Root.scene);
            floor.transform.SetParent(fixture.Root.transform, false);
            floor.transform.position = point - Vector3.up * 4.1f;
            floor.AddComponent<BoxCollider>().size = new Vector3(1f, .2f, 1f);
            fixture.Player.position = point - Vector3.up * .25f;
            Physics.SyncTransforms();
            var altitude = typeof(AarisOfflineDrop).GetMethod("TryGetDistanceToSupport", Hidden);
            object[] support = { 0f, 5f };
            check((bool)altitude.Invoke(fixture.Drop, support) &&
                Mathf.Abs((float)support[0] - 3.75f) < .02f,
                "altimeter-ray-reaches-real-floor-below-terrain-hole");
            fixture.Player.position = point + Vector3.up * .10f;
            check(!(bool)correction.Invoke(fixture.Drop, new object[] { before }) &&
                !fixture.Drop.HasLanded && fixture.Player.position.y == .10f,
                "touchdown-does-not-snap-to-heightfield-hole");
            check((bool)find.Invoke(fixture.Drop, args) && Vector3.Distance((Vector3)args[1], point) > 1f,
                "ocean-recovery-skips-heightfield-hole");

            data.SetHoles(holeX, holeZ, new bool[,] { { true }, { true } });
            tile.enabled = false;
            Physics.SyncTransforms();
            check(!(bool)correction.Invoke(fixture.Drop, new object[] { before }) && !fixture.Drop.HasLanded,
                "touchdown-rejects-disabled-terrain-collider");
            tile.enabled = true;
            Physics.SyncTransforms();
            check(tile.Raycast(ray, out _, 3f) &&
                (bool)correction.Invoke(fixture.Drop, new object[] { before }) && fixture.Drop.HasLanded,
                "touchdown-correction-still-landed-on-solid-terrain");
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Player;
            internal readonly AarisOfflineDrop Drop;
            internal readonly AarisNearbyColliders Index;
            internal readonly BoxCollider Ground, Roof, AuthoredOff;
            private readonly CharacterController capsule;
            internal int Queries => Get<int>(Index, "query");

            internal Fixture(Scene scene, Vector3? shoreWall = null)
            {
                Root = new GameObject("Temporary airborne collider QA");
                SceneManager.MoveGameObjectToScene(Root, scene);
                Player = Create("Airborne player").transform;
                Player.position = new Vector3(0f, 500f, 0f);
                capsule = Player.gameObject.AddComponent<CharacterController>();
                capsule.height = 1.8f;
                capsule.radius = .3f;
                capsule.center = Vector3.up * .9f;
                Drop = Player.gameObject.AddComponent<AarisOfflineDrop>();
                Set(Drop, "controlsSuspended", true);
                Set(Drop, "phase", AarisOfflineDrop.DropPhase.Freefall);
                Set(Drop, "airborneSince", Time.time - 10f);
                Set(Drop, "sampledGroundClearance", 500f);
                Ground = Floor("Ground", 0f, 0f, true);
                Roof = Floor("Raised roof", 400f, 250f, true);
                if (shoreWall.HasValue)
                {
                    Roof.transform.position = shoreWall.Value + Vector3.up * 1.5f;
                    Roof.size = new Vector3(2f, 3f, 2f);
                }
                AuthoredOff = Floor("Authored off", 800f, 700f, false);
                var colliders = new Collider[] { Ground, Roof, AuthoredOff };
                Index = Create("Collider index").AddComponent<AarisNearbyColliders>();
                int count = colliders.Length;
                Set(Index, "target", Player);
                Set(Index, "drop", Drop);
                Set(Index, "obstacles", colliders);
                Set(Index, "worldBounds", new Bounds[count]);
                Set(Index, "localBoxBounds", new Bounds[count]);
                Set(Index, "worldToBox", new Matrix4x4[count]);
                Set(Index, "streamed", new bool[count]);
                Set(Index, "disabledByStreaming", new bool[count]);
                Set(Index, "visited", new int[count]);
                Set(Index, "wanted", new int[count]);
                Set(Index, "probeVisited", new int[count]);
                Set(Index, "colliderReleaseQueued", new bool[count]);
                Set(Index, "active", new List<int>(count));
                Set(Index, "nextActive", new List<int>(count));
                var add = typeof(AarisNearbyColliders).GetMethod("IndexCollider", Hidden);
                for (int i = 0; i < count; i++) add.Invoke(Index, new object[] { i });
                Set(Index, "indexReady", true);
                Set(Index, "lastPosition", Player.position);
                Set(Index, "nextCheck", Time.unscaledTime + 60f);
                for (int i = 0; i < count; i++)
                {
                    if (!Get<bool[]>(Index, "streamed")[i]) continue;
                    colliders[i].enabled = false;
                    Get<bool[]>(Index, "disabledByStreaming")[i] = true;
                }
            }

            internal GameObject Create(string name)
            {
                var obj = new GameObject(name);
                SceneManager.MoveGameObjectToScene(obj, Root.scene);
                obj.transform.SetParent(Root.transform, false);
                return obj;
            }

            private BoxCollider Floor(string name, float x, float top, bool on)
            {
                var obj = Create(name);
                obj.transform.position = new Vector3(x, top - 1f, 0f);
                var collider = obj.AddComponent<BoxCollider>();
                collider.size = new Vector3(40f, 2f, 40f);
                collider.enabled = on;
                return collider;
            }

            internal bool ReachesFloor(float top)
            {
                Physics.SyncTransforms();
                CollisionFlags flags = CollisionFlags.None;
                // The authored upper dive speed is 90m/s; each synthetic
                // movement remains within the real motor's 0.2s step cap.
                for (int i = 0; i < 36 && (flags & CollisionFlags.Below) == 0; i++)
                    flags = capsule.Move(Vector3.down * 18f);
                return (flags & CollisionFlags.Below) != 0 && Player.position.y >= top - .1f &&
                    Player.position.y < top + .5f;
            }

            public void Dispose()
            {
                // Skip the gameplay flight-abort handoff for this synthetic
                // actor; it never acquired camera/UI or player ownership.
                Set(Drop, "controlsSuspended", false);
                Object.DestroyImmediate(Root);
            }
        }
    }
}
#endif
