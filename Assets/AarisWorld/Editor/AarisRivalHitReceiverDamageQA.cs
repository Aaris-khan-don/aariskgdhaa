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
    /// <summary>Native query, damage and action-clearance checks for the registered rival hit body.</summary>
    [InitializeOnLoad]
    public static class AarisRivalHitReceiverDamageQA
    {
        private const string Key = "AarisRivalHitReceiverDamageQA";
        private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;
        private static readonly Vector3 Origin = new Vector3(100f, 10f, 100f);
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-rival-hit-damage");

        static AarisRivalHitReceiverDamageQA() { EditorApplication.update += Tick; }

        public static void Run() => RunConfiguration(false);
        public static void RunActionClearance() => RunConfiguration(true);

        private static void RunConfiguration(bool actionClearance)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling, "BATCH_IDLE_EDITOR_REQUIRED");
            Directory.CreateDirectory(Folder);
            SessionState.SetBool(Key + "ActionClearance", actionClearance);
            SessionState.SetString(Key, "starting");
            SessionState.SetInt(Key + "Exit", 1);
            SessionState.SetFloat(Key + "Deadline", (float)EditorApplication.timeSinceStartup + 90f);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static void Require(bool value, string reason)
        { if (!value) throw new InvalidOperationException(reason); }

        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Methods).Invoke(target, args);

        private static T Get<T>(object target, string name) =>
            (T)target.GetType().GetProperty(name, Methods).GetValue(target);

        private static void Tick()
        {
            string state = SessionState.GetString(Key, "");
            if (state.Length == 0) return;
            if (state == "stopping")
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetString(Key, "");
                EditorApplication.Exit(SessionState.GetInt(Key + "Exit", 1));
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "Deadline", 0f))
            { Finish(1, "RESULT=FAIL REASON=PLAY_TIMEOUT\n"); return; }
            if (!EditorApplication.isPlaying || Time.frameCount < 3) return;
            bool actionClearance = SessionState.GetBool(Key + "ActionClearance", false);
            var report = new StringBuilder("UNITY=" + Application.unityVersion +
                (actionClearance ? "\nMODE=REAL_PLAY_NATIVE_ACTION_CLEARANCE\n" :
                    "\nMODE=REAL_PLAY_NATIVE_QUERY_AND_DAMAGE\n"));
            string[] cases = actionClearance ? new[] {
                "clearance-grenade-hand-stale", "clearance-grenade-sweep-stale",
                "clearance-grenade-release-stale", "clearance-grenade-sweep-current",
                "clearance-grenade-sweep-wall", "clearance-gloo-ray-stale",
                "clearance-gloo-ray-current", "clearance-gloo-ray-wall",
                "clearance-gloo-cover-stale", "clearance-gloo-cover-current",
                "clearance-gloo-cover-wall", "clearance-gloo-aim-stale",
                "clearance-gloo-aim-current", "clearance-gloo-aim-wall"
            } : new[] { "body-region", "head-region", "ordinary-child-body",
                "frag-current-distance-once", "frag-stale-only-outside-radius",
                "frag-current-only-inside-radius", "receiver-disable-restores-source" };
            int failed = 0;
            foreach (string name in cases)
            {
                try { Check(name, report); report.AppendLine("PASS " + name); }
                catch (Exception error)
                {
                    failed++;
                    Exception cause = error is TargetInvocationException && error.InnerException != null
                        ? error.InnerException : error;
                    report.AppendLine("FAIL " + name + " " + cause.GetType().Name + " " + cause.Message);
                }
            }
            report.AppendLine("RESULT=" + (failed == 0 ? "PASS" : "FAIL") + " CASES=" + cases.Length);
            Finish(failed == 0 ? 0 : 1, report.ToString());
        }

        private static void Finish(int exit, string report)
        {
            string file = SessionState.GetBool(Key + "ActionClearance", false)
                ? "clearance-report.txt" : "report.txt";
            File.WriteAllText(Path.Combine(Folder, file), report);
            Debug.Log(report);
            SessionState.SetInt(Key + "Exit", exit);
            SessionState.SetString(Key, "stopping");
            EditorApplication.isPlaying = false;
        }

        private static void Check(string name, StringBuilder report)
        {
            if (name.StartsWith("clearance-", StringComparison.Ordinal))
            { CheckActionClearance(name, report); return; }
            var root = new GameObject("Temporary registered hit-body damage fixture");
            try
            {
                var victim = new GameObject("Damage victim"); victim.transform.SetParent(root.transform, false);
                victim.transform.position = Origin;
                var health = victim.AddComponent<AarisOfflineHealth>();
                var cc = victim.AddComponent<CharacterController>();
                cc.enabled = false;
                cc.height = 1.8f; cc.center = Vector3.up * .9f; cc.radius = .31f;
                cc.skinWidth = .05f; cc.minMoveDistance = 0f; cc.enabled = true;
                Physics.SyncTransforms(); // Initial fixture admission only.
                var receiver = typeof(AarisRivalHitReceiver).GetMethod("Create", Methods)
                    .Invoke(null, new object[] { cc });
                Require(receiver != null && (bool)Call(receiver, "SetActive", true), "QUERY_BODY_NOT_ADMITTED");
                Call(receiver, "Publish");
                Collider query = Get<Collider>(receiver, "QueryCollider");
                Require(query != null && victim.layer == 2, "SOURCE_QUERY_AUTHORITY_NOT_TRANSFERRED");
                var attacker = new GameObject("Attacker"); attacker.transform.SetParent(root.transform, false);
                int damageEvents = 0; GameObject recordedAttacker = null;
                health.Damaged += (_, __, who) => { damageEvents++; recordedAttacker = who; };

                if (name == "receiver-disable-restores-source")
                {
                    Call(receiver, "SetActive", false);
                    Require(victim.layer == 0 && (!query.enabled || !query.gameObject.activeInHierarchy), "SOURCE_LAYER_OR_PROXY_NOT_RESTORED");
                    Require(Physics.Raycast(Origin + new Vector3(-1f, .9f, 0f), Vector3.right,
                        out RaycastHit sourceHit, 2f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore) && sourceHit.collider == cc,
                        "DISABLED_PROXY_LEFT_NO_CANONICAL_RECEIVER");
                    return;
                }

                float stationaryDamageDistance = 0f;
                if (name.StartsWith("frag-", StringComparison.Ordinal))
                {
                    // Preserve the original engine's damage surface, measured
                    // ONCE while the original controller is stationary. Bounds
                    // and nominal radius do not define ClosestPoint geometry.
                    Vector3 relativeBlast = name == "frag-stale-only-outside-radius" ? Vector3.back * 5.8f :
                        name == "frag-current-only-inside-radius" ? Vector3.forward * 4.9f : Vector3.back * 2f;
                    Vector3 baselineBlast = Origin + Vector3.up * .9f + relativeBlast;
                    stationaryDamageDistance = Vector3.Distance(cc.ClosestPoint(baselineBlast), baselineBlast);
                }
                float movement = name == "frag-stale-only-outside-radius" ? 1f : .42f;
                cc.Move(Vector3.forward * movement);
                Call(receiver, "Publish");
                Vector3 feet = victim.transform.position;
                Require(Mathf.Abs(feet.z - Origin.z - movement) < .002f, "REAL_CCT_MOTION_MISSING");

                if (name.StartsWith("frag-", StringComparison.Ordinal))
                {
                    bool leavesRadius = name == "frag-stale-only-outside-radius";
                    bool entersRadius = name == "frag-current-only-inside-radius";
                    Vector3 blast = leavesRadius
                        ? Origin + Vector3.up * .9f + Vector3.back * 4.8f
                        : feet + Vector3.up * .9f + (entersRadius ? Vector3.forward * 4.9f : Vector3.back * 2f);
                    float currentDistance = Vector3.Distance(cc.ClosestPoint(blast), blast);
                    float queryDistance = Vector3.Distance(query.ClosestPoint(blast), blast);
                    bool sourceOverlaps = false, queryOverlaps = false;
                    foreach (Collider overlap in Physics.OverlapSphere(blast, 5f, ~0, QueryTriggerInteraction.Ignore))
                    { sourceOverlaps |= overlap == cc; queryOverlaps |= overlap == query; }
                    report.AppendLine("CONTROL " + name + " source-overlap=" + sourceOverlaps +
                        " query-overlap=" + queryOverlaps + " canonical-distance=" + currentDistance.ToString("F4") +
                        " query-distance=" + queryDistance.ToString("F4"));
                    Require(!cc.Raycast(new Ray(feet + Vector3.up * .9f + Vector3.left, Vector3.right), out _, 2f),
                        "OLD_NATIVE_CCT_CONTROL_ALREADY_PUBLISHED");
                    // Native overlap publication and logical ClosestPoint have
                    // different clocks. Prove admission independently of falloff.
                    if (leavesRadius)
                        Require(sourceOverlaps && !queryOverlaps && currentDistance > 5f,
                            "OLD_ONLY_NATIVE_OVERLAP_CONTROL_MISSING");
                    else if (entersRadius)
                        Require(!sourceOverlaps && queryOverlaps && currentDistance < 5f,
                            "CURRENT_ONLY_NATIVE_OVERLAP_CONTROL_MISSING");
                    else Require(sourceOverlaps && queryOverlaps, "TWO_NATIVE_RECEIVERS_NOT_OBSERVED");
                    float expectedDistance = stationaryDamageDistance;
                    report.AppendLine("BASELINE " + name + " stationary-native-distance=" + expectedDistance.ToString("F4"));
                    Require(Mathf.Abs(currentDistance - expectedDistance) < .002f &&
                        Mathf.Abs(queryDistance - expectedDistance) < .002f,
                        "STATIONARY_NATIVE_DAMAGE_SURFACE_CHANGED");
                    var grenadeNode = new GameObject("Actual detonation authority");
                    grenadeNode.transform.SetParent(root.transform, false); grenadeNode.transform.position = blast;
                    var grenade = grenadeNode.AddComponent<AarisOfflineFragGrenade>();
                    typeof(AarisOfflineFragGrenade).GetField("owner", Methods).SetValue(grenade, attacker);
                    Call(grenade, "Detonate");
                    float expected = expectedDistance > 5f ? 0f : 135f * (1f - expectedDistance * expectedDistance / 25f);
                    Require(Mathf.Abs(200f - health.CurrentHealth - expected) < .02f, "BLAST_CHANGED_CANONICAL_DAMAGE_DISTANCE");
                    Require(damageEvents == (expected > 0f ? 1 : 0), "BLAST_EVENT_COUNT_WRONG");
                    Require(expected == 0f || recordedAttacker == attacker, "BLAST_ATTACKER_LOST");
                    report.AppendLine("MEASURE " + name + " current-distance=" + currentDistance.ToString("F4") +
                        " query-distance=" + queryDistance.ToString("F4") + " damage=" + (200f - health.CurrentHealth).ToString("F4"));
                    return;
                }

                Collider struck; Vector3 hitPoint;
                if (name == "ordinary-child-body")
                {
                    var arm = new GameObject("Ordinary arm"); arm.transform.SetParent(victim.transform, false);
                    arm.transform.localPosition = new Vector3(.6f, 1.65f, 0f);
                    struck = arm.AddComponent<BoxCollider>();
                    ((BoxCollider)struck).size = Vector3.one * .1f;
                    hitPoint = arm.transform.position;
                }
                else
                {
                    float height = name == "head-region" ? 1.45f : 1.40f;
                    Require(Physics.Raycast(feet + new Vector3(-1f, height, 0f), Vector3.right,
                        out RaycastHit hit, 2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                        hit.collider == query, "CURRENT_BODY_NATIVE_SHOT_MISSED");
                    struck = hit.collider; hitPoint = hit.point;
                }
                MethodInfo damage = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Methods, null,
                    new[] { typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?), typeof(float) }, null);
                Require((bool)damage.Invoke(null, new object[] { struck, 20f, attacker, (Vector3?)hitPoint, 1.75f }),
                    "REAL_GUN_DAMAGE_REJECTED");
                float expectedLoss = name == "head-region" ? 35f : 20f;
                Require(Mathf.Abs(200f - health.CurrentHealth - expectedLoss) < .001f,
                    "CANONICAL_BODY_HEAD_THRESHOLD_CHANGED");
                Require(damageEvents == 1 && recordedAttacker == attacker, "GUN_EVENT_OR_ATTACKER_WRONG");
            }
            finally
            {
                root.SetActive(false); Object.Destroy(root);
            }
        }

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, Methods).SetValue(target, value);

        private static void CheckActionClearance(string name, StringBuilder report)
        {
            var root = new GameObject("Temporary current-pose action clearance fixture");
            try
            {
                bool stale = name.EndsWith("-stale", StringComparison.Ordinal);
                bool current = name.EndsWith("-current", StringComparison.Ordinal);
                bool wallCase = name.EndsWith("-wall", StringComparison.Ordinal);
                bool grenade = name.Contains("-grenade-");
                bool aim = name.Contains("-gloo-aim-");
                bool cover = name.Contains("-gloo-cover-");
                float obstacleZ = grenade ? (name.Contains("-hand-") ? 0f :
                    name.Contains("-release-") ? .85f : .425f) : aim ? 1.8f : 3f;
                Vector3 obstacleFeet = Origin + Vector3.up * .08f + Vector3.forward * obstacleZ;

                // The inactive input owner avoids unrelated Start/HUD/visual
                // work. These are explicit production clearance-method tests;
                // the separate player suite exercises real input and launch.
                var input = new GameObject("Inactive clearance method owner");
                input.transform.SetParent(root.transform, false); input.SetActive(false);
                input.transform.position = Origin;
                var hud = input.AddComponent<AarisOfflineTacticalHUD>();
                AarisOfflineGlooWall gloo = grenade ? null : input.AddComponent<AarisOfflineGlooWall>();
                Camera aimCamera = null;
                if (!grenade)
                {
                    var floor = new GameObject("Native support floor", typeof(BoxCollider));
                    floor.transform.SetParent(root.transform, false);
                    floor.transform.position = Origin + Vector3.down * .5f;
                    floor.GetComponent<BoxCollider>().size = new Vector3(20f, 1f, 20f);
                    SetField(gloo, "proposedPoint", Origin + Vector3.forward * 3f);
                    SetField(gloo, "proposedRotation", Quaternion.identity);
                    if (aim)
                    {
                        var cameraNode = new GameObject("Native reticle ray", typeof(Camera));
                        cameraNode.transform.SetParent(root.transform, false);
                        cameraNode.transform.SetPositionAndRotation(Origin + new Vector3(0f, 3f, -1f),
                            Quaternion.LookRotation(new Vector3(0f, -.5f, 1f)));
                        aimCamera = cameraNode.GetComponent<Camera>(); aimCamera.enabled = false;
                        var motor = input.GetComponent<AarisThirdPersonPlayer>();
                        SetField(motor, "followCamera", aimCamera); SetField(gloo, "motor", motor);
                    }
                }

                var victim = new GameObject("Moving native rival", typeof(AarisOfflineHealth));
                victim.transform.SetParent(root.transform, false);
                victim.transform.position = obstacleFeet + (stale ? Vector3.zero : Vector3.right * 4f);
                var cc = victim.AddComponent<CharacterController>(); cc.enabled = false;
                cc.height = 1.8f; cc.center = Vector3.up * .9f; cc.radius = .31f;
                cc.skinWidth = .05f; cc.minMoveDistance = 0f; cc.enabled = true;
                Collider wall = null;
                if (wallCase)
                {
                    var node = new GameObject("Ordinary solid obstruction", typeof(BoxCollider));
                    node.transform.SetParent(root.transform, false);
                    node.transform.position = obstacleFeet + Vector3.up * (grenade ? 1.4f : 1f);
                    var box = node.GetComponent<BoxCollider>();
                    box.size = grenade ? new Vector3(.2f, .3f, .15f) : new Vector3(.3f, 2f, .3f);
                    wall = box;
                }
                Physics.SyncTransforms(); // Initial admission only, before the rival moves.
                var receiver = typeof(AarisRivalHitReceiver).GetMethod("Create", Methods)
                    .Invoke(null, new object[] { cc });
                Require(receiver != null && (bool)Call(receiver, "SetActive", true), "CLEARANCE_RECEIVER_NOT_ADMITTED");
                Vector3 move = Vector3.right * (current ? -4f : 4f);
                Vector3 before = victim.transform.position; cc.Move(move); Call(receiver, "Publish");
                Require(Vector3.Distance(victim.transform.position, before + move) < .01f,
                    "CLEARANCE_RIVAL_DID_NOT_MOVE");
                Collider query = Get<Collider>(receiver, "QueryCollider");
                bool oldHit = false, currentHit = false, wallHit = false;
                float oldNormalY = -1f;
                if (grenade)
                {
                    Vector3 hand = Origin + Vector3.up * 1.4f;
                    Collider[] hits = name.Contains("-hand-") ? Physics.OverlapSphere(hand, .15f, ~0,
                        QueryTriggerInteraction.Ignore) : name.Contains("-release-") ?
                        Physics.OverlapSphere(hand + Vector3.forward * .85f, .15f, ~0,
                            QueryTriggerInteraction.Ignore) : null;
                    if (hits != null)
                        foreach (Collider hit in hits)
                        { oldHit |= hit == cc; currentHit |= hit == query; wallHit |= hit == wall; }
                    else
                        foreach (RaycastHit hit in Physics.SphereCastAll(hand, .15f, Vector3.forward,
                            .85f, ~0, QueryTriggerInteraction.Ignore))
                        { oldHit |= hit.collider == cc; currentHit |= hit.collider == query; wallHit |= hit.collider == wall; }
                }
                else if (cover)
                {
                    // The actual authored cover is 3.78 x 2.30 x .84m, with
                    // its centre .13m behind the placement point. Match its
                    // clearance envelope without consulting the tested result.
                    Vector3 center = Origin + new Vector3(0f, 1.2075f, 2.87f);
                    foreach (Collider hit in Physics.OverlapBox(center, new Vector3(1.93f, 1.1325f, .46f),
                        Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
                    { oldHit |= hit == cc; currentHit |= hit == query; wallHit |= hit == wall; }
                }
                else
                {
                    Vector3 origin = aim ? aimCamera.transform.position : Origin + Vector3.up * 1.1f;
                    Vector3 direction = aim ? aimCamera.transform.forward : Vector3.forward;
                    foreach (RaycastHit hit in Physics.RaycastAll(origin, direction, aim ? 18f : 5f,
                        ~0, QueryTriggerInteraction.Ignore))
                    {
                        oldHit |= hit.collider == cc; currentHit |= hit.collider == query; wallHit |= hit.collider == wall;
                        if (hit.collider == cc) oldNormalY = Mathf.Max(oldNormalY, hit.normal.y);
                    }
                }
                report.AppendLine("CONTROL " + name + " old=" + oldHit + " current=" + currentHit +
                    " wall=" + wallHit + " old-normal-y=" + oldNormalY.ToString("F4"));
                Require(oldHit == stale && currentHit == current && wallHit == wallCase,
                    "CLEARANCE_NATIVE_CONTROL_MEMBERSHIP_WRONG");
                if (aim && stale) Require(oldNormalY >= .766f, "OLD_HEAD_DID_NOT_EXPOSE_RETICLE_DISTANCE_BUG");

                if (grenade)
                {
                    object[] release = { Vector3.forward, Vector3.zero };
                    bool accepted = (bool)Call(hud, "TryGetGrenadeRelease", release);
                    Require(accepted == stale, "GRENADE_CLEARANCE_WRONG_AUTHORITY");
                    Require(Vector3.Distance((Vector3)release[1], Origin + new Vector3(0f, 1.4f, .85f)) < .002f,
                        "GRENADE_RELEASE_GEOMETRY_CHANGED");
                }
                else if (cover)
                    Require((bool)Call(gloo, "HasCoverClearance", Origin.y) == stale,
                        "GLOO_OVERLAP_WRONG_AUTHORITY");
                else if (aim)
                {
                    Call(gloo, "UpdatePlacement");
                    bool valid = (bool)gloo.GetType().GetField("placementValid", Methods).GetValue(gloo);
                    Vector3 point = (Vector3)gloo.GetType().GetField("proposedPoint", Methods).GetValue(gloo);
                    Require(valid == stale, "GLOO_RETICLE_VALIDITY_WRONG_AUTHORITY");
                    if (stale) Require(Mathf.Abs(point.z - Origin.z - 5f) < .03f,
                        "OLD_NATIVE_HEAD_BIASED_RETICLE_PLACEMENT_DISTANCE");
                }
                else
                {
                    float distance = (float)Call(gloo, "FindOpenDistance", Origin, Vector3.forward, 5f);
                    Require(stale ? Mathf.Abs(distance - 5f) < .002f : distance < 2.3f,
                        "GLOO_FORWARD_RAY_WRONG_AUTHORITY");
                }
            }
            finally { root.SetActive(false); Object.Destroy(root); }
        }
    }
}
#endif
