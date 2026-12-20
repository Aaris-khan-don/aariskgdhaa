#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Actual PhysX/production detonation in an unsaved Play Mode scene.
    // The authored map and its collider residency are never changed or saved.
    [InitializeOnLoad]
    public static class AarisFragCoverConsistencyQA
    {
        private const string Session = "AarisFragCoverConsistencyQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-frag-cover-qa");
        private static StringBuilder report;
        private static bool runtimeError;

        static AarisFragCoverConsistencyQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Active", false);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session + "Active", false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Session + "Active", true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session + "Active", false) || !EditorApplication.isPlaying ||
                Time.frameCount < 3 || SessionState.GetBool(Session + "Tested", false)) return;
            SessionState.SetBool(Session + "Tested", true);
            Test();
        }

        private static object Read(object target, string field) =>
            target.GetType().GetField(field, Private).GetValue(target);
        private static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, Private).SetValue(target, value);
        private static object Call(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, Private).Invoke(target, args);
        private static GameObject Child(Transform parent, string name, Vector3 position)
        {
            var result = new GameObject(name);
            result.transform.SetParent(parent, false);
            result.transform.position = position;
            return result;
        }
        private static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static void Log(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
        }

        private static AarisNearbyColliders Index(GameObject parent, BoxCollider wall,
            Transform anchor)
        {
            var cover = parent.AddComponent<AarisNearbyColliders>();
            cover.enabled = false;
            Set(cover, "obstacles", new Collider[] { wall });
            Set(cover, "worldBounds", new Bounds[1]);
            Set(cover, "localBoxBounds", new Bounds[1]);
            Set(cover, "worldToBox", new Matrix4x4[1]);
            Set(cover, "streamed", new bool[1]);
            Set(cover, "disabledByStreaming", new bool[1]);
            Set(cover, "probeVisited", new int[1]);
            Set(cover, "target", anchor);
            Call(cover, "IndexCollider", 0);
            Set(cover, "indexReady", true);
            Set(cover, "query", 1);
            Set(cover, "lastPosition", anchor.position);
            cover.enabled = true;
            return cover;
        }

        private static AarisOfflineFragGrenade Grenade(Transform root, Vector3 position,
            GameObject thrower, AarisNearbyColliders cover)
        {
            var actor = Child(root, "Production frag fixture", position);
            actor.AddComponent<SphereCollider>().radius = .13f;
            var body = actor.AddComponent<Rigidbody>();
            body.useGravity = false;
            var frag = actor.AddComponent<AarisOfflineFragGrenade>();
            Call(frag, "Launch", body, Vector3.zero, thrower);
            Check(Read(frag, "blastCover") == cover, "Launch caches the existing world cover index");
            return frag;
        }

        private static void Explode(AarisOfflineFragGrenade grenade)
        {
            Physics.SyncTransforms();
            Call(grenade, "Detonate");
            Check(Read(grenade, "blastCover") == null, "Detonation releases cached cover reference");
            Check(Read(grenade, "ignoredThrower") == null, "Detonation releases ignored thrower collider");
            Object.DestroyImmediate(grenade.gameObject);
        }

        private static void Test()
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false;
            Application.logMessageReceived += Log;
            var root = new GameObject("Temporary frag cover QA");
            int exit = 1;
            try
            {
                var thrower = Child(root.transform, "Thrower", Origin);
                Vector3 blast = Origin + new Vector3(65f, 1f, 0f);
                var victim = Child(root.transform, "Victim", Origin + new Vector3(69f, 0f, 0f));
                var health = victim.AddComponent<AarisOfflineHealth>();
                var body = victim.AddComponent<SphereCollider>();
                body.center = Vector3.up;
                body.radius = .2f;
                int notifications = 0;
                health.Damaged += (hp, amount, attacker) => notifications++;
                var wallObject = Child(root.transform, "Streamable divider",
                    Origin + new Vector3(66.5f, 1f, 0f));
                var wall = wallObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(.2f, 3f, .6f);
                Physics.SyncTransforms();
                var coverObject = Child(root.transform, "Existing cover index", Origin);
                var cover = Index(coverObject, wall, thrower.transform);

                var firstCapsule = thrower.AddComponent<CharacterController>();
                var secondThrower = Child(root.transform, "Second thrower", Origin + Vector3.back * 12f);
                var secondCapsule = secondThrower.AddComponent<CharacterController>();
                var reused = Grenade(root.transform, blast, thrower, cover);
                var grenadeCollider = reused.GetComponent<Collider>();
                Check(Physics.GetIgnoreCollision(grenadeCollider, firstCapsule),
                    "Original launch ignores only its owner capsule");
                Call(reused, "Launch", reused.GetComponent<Rigidbody>(), Vector3.zero, secondThrower);
                Check(!Physics.GetIgnoreCollision(grenadeCollider, firstCapsule) &&
                    Physics.GetIgnoreCollision(grenadeCollider, secondCapsule),
                    "Reused grenade restores old owner collision and ignores new owner");
                Explode(reused);
                Check(health.CurrentHealth == 200f && notifications == 0,
                    "Active physical divider blocks real blast damage");
                wall.enabled = false;
                ((bool[])Read(cover, "disabledByStreaming"))[0] = true;
                Physics.SyncTransforms();
                Check(Physics.Raycast(blast, Vector3.right, out RaycastHit physical, 5f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && physical.collider == body,
                    "PhysX alone cannot see the streamed-out divider");
                Explode(Grenade(root.transform, blast, thrower, cover));
                Check(health.CurrentHealth == 200f && notifications == 0,
                    "Streamed-out divider beyond 55m still blocks real blast damage");

                // Both endpoints are now inside the active radius, but the
                // disabled collider is pending activation. The ray exceeds 3m.
                Set(cover, "lastPosition", Origin + Vector3.right * 65f);
                Explode(Grenade(root.transform, blast, thrower, cover));
                Check(health.CurrentHealth == 200f && notifications == 0,
                    "Pending nearby collider activation cannot leak a longer blast ray");

                // A removed/trigger/Ignore Raycast obstacle must not turn into
                // phantom cover because its cached bounds still intersect.
                var probe = Grenade(root.transform, blast, thrower, cover);
                Vector3 near = body.ClosestPoint(blast);
                wall.isTrigger = true;
                Check((bool)Call(probe, "HasBlastLineOfSight", blast, near, victim.transform),
                    "Trigger divider remains nonblocking while streamed out");
                wall.isTrigger = false;
                var virtualRay = new Ray(blast, (near - blast).normalized);
                float virtualDistance = Vector3.Distance(blast, near);
                Check((bool)Call(cover, "HasStreamedShotCover", virtualRay, virtualDistance),
                    "Virtual shot respects ordinary-layer streamed cover");
                wallObject.layer = 2;
                Check((bool)Call(probe, "HasBlastLineOfSight", blast, near, victim.transform),
                    "Ignore Raycast layer matches physical combat queries");
                Check(!(bool)Call(cover, "HasStreamedShotCover", virtualRay, virtualDistance),
                    "Virtual shot ignores streamed Ignore Raycast cover");
                wall.enabled = true;
                Check(!(bool)Call(cover, "HasStreamedShotCover", virtualRay, virtualDistance),
                    "Virtual shot ignores active Ignore Raycast cover");
                wallObject.layer = 0;
                Check((bool)Call(cover, "HasStreamedShotCover", virtualRay, virtualDistance),
                    "Virtual shot respects ordinary-layer active cover");
                wall.enabled = false;
                ((bool[])Read(cover, "disabledByStreaming"))[0] = false;
                Check((bool)Call(probe, "HasBlastLineOfSight", blast, near, victim.transform),
                    "Authored-disabled collider does not become phantom cover");
                ((bool[])Read(cover, "disabledByStreaming"))[0] = true;
                cover.enabled = false;
                Physics.SyncTransforms();
                Check(wall.enabled && !(bool)Call(probe, "HasBlastLineOfSight", blast, near, victim.transform),
                    "Disabled streamer restores physical cover and preserves blast blocking");
                cover.enabled = true;
                wall.enabled = false;
                ((bool[])Read(cover, "disabledByStreaming"))[0] = true;

                // Destroying the thrower cannot drop the cached flight's cover.
                Object.DestroyImmediate(thrower);
                Explode(probe);
                Check(health.CurrentHealth == 200f,
                    "Thrower destruction before fuse expiry retains wall protection");

                // Two limbs share one damage receiver. The closer body ray is
                // blocked; a farther exposed limb must still accept one hit.
                victim.transform.position = Origin + new Vector3(68f, 0f, 0f);
                var limb = Child(victim.transform, "Exposed limb",
                    Origin + new Vector3(68f, 1f, 1.5f));
                var limbCollider = limb.AddComponent<SphereCollider>();
                limbCollider.radius = .2f;
                Physics.SyncTransforms();
                float exposedDistance = Vector3.Distance(blast, limbCollider.ClosestPoint(blast));
                float expectedLoss = 135f * (1f - exposedDistance * exposedDistance / 25f);
                Explode(Grenade(root.transform, blast, null, cover));
                Check(notifications == 1 && Mathf.Abs((200f - health.CurrentHealth) - expectedLoss) < .03f,
                    "Strongest exposed limb damages once without blocked-limb overcount");

                wallObject.SetActive(false);
                health.RestoreHealth(200f);
                Explode(Grenade(root.transform, blast, null, cover));
                Check(notifications == 2 && health.CurrentHealth < 200f,
                    "Removed divider allows one ordinary blast hit");
                Check(!runtimeError, "No runtime errors in real blast and cover fixtures");
                report.AppendLine("RESULT=PASS");
                exit = 0;
            }
            catch (Exception error) { report.AppendLine("RESULT=FAIL\n" + error.GetBaseException()); }
            finally
            {
                Object.DestroyImmediate(root);
                Application.logMessageReceived -= Log;
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
