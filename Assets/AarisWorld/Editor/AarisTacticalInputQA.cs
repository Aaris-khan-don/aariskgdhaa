#if UNITY_EDITOR
using System;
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
    /// <summary>Temporary control-state audit; no scene saves or Play transition.</summary>
    public static class AarisTacticalInputQA
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);

        private static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, Private).SetValue(target, value);
        private static T Get<T>(object target, string field) =>
            (T)target.GetType().GetField(field, Private).GetValue(target);
        private static void Call(object target, string method, params object[] args)
        {
            // A missing lifecycle callback is the baseline behavior under test.
            target.GetType().GetMethod(method, Private)?.Invoke(target, args);
        }

        [MenuItem("Aaris/CI/Verify tactical pause and control authority")]
        public static void Run()
        {
            string[] cases = {
                "start-paused", "start-disabled", "start-motor-disabled", "start-inactive",
                "finish-paused", "finish-disabled", "finish-motor-disabled", "finish-inactive",
                "focus-lost", "application-paused", "focus-retained", "application-resumed",
                "start-valid", "finish-valid", "throw-paused", "throw-disabled",
                "throw-motor-disabled", "throw-inactive", "throw-cooldown", "throw-empty",
                "wall-paused", "wall-motor-disabled", "wall-disabled", "wall-inactive",
                "aim-paused", "aim-motor-disabled", "wall-valid", "start-dead",
                "finish-dead", "throw-dead", "supply-backpack", "supply-carrier",
                "supply-wall", "supply-frag", "supply-cue"
            };
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            int failures = 0;
            Scene original = SceneManager.GetActiveScene();
            Scene temporary = default(Scene);
            float previousTimeScale = Time.timeScale;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                bool emptyBatchScene = Application.isBatchMode &&
                    string.IsNullOrEmpty(original.path) && original.rootCount == 0;
                if (!emptyBatchScene)
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                foreach (string kind in cases)
                {
                    bool passed;
                    string detail;
                    try { passed = Check(kind, out detail); }
                    catch (Exception ex) { passed = false; detail = ex.GetType().Name; }
                    report.AppendLine((passed ? "PASS " : "FAIL ") + kind + " " + detail);
                    if (!passed) failures++;
                }
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine("FAIL " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                Time.timeScale = previousTimeScale;
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded)
                    EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (failures == 0 ? "PASS" : "FAIL"));
            string folder = Path.Combine(Path.GetTempPath(), "aaris-tactical-input-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(failures == 0 ? 0 : 1);
        }

        private static bool Check(string kind, out string detail)
        {
            Time.timeScale = 1f;
            var actor = new GameObject("Aaris temporary tactical QA");
            actor.transform.position = Origin;
            try
            {
                var motor = actor.AddComponent<AarisThirdPersonPlayer>();
                var cameraObj = new GameObject("Temporary aim camera");
                cameraObj.transform.SetParent(actor.transform, false);
                var camera = cameraObj.AddComponent<Camera>();
                camera.enabled = false;
                Set(motor, "followCamera", camera);
                var health = actor.AddComponent<AarisOfflineHealth>();
                Set(health, "current", 100f);
                var wall = actor.AddComponent<AarisOfflineGlooWall>();
                Set(wall, "motor", motor);
                var hud = actor.AddComponent<AarisOfflineTacticalHUD>();
                Set(hud, "motor", motor);
                Set(hud, "medicalHealth", health);
                Set(hud, "gloo", wall);
                Set(hud, "medkits", 1);
                bool finish = kind.StartsWith("finish-", StringComparison.Ordinal);
                bool lifecycle = kind == "focus-lost" || kind == "application-paused" ||
                    kind == "focus-retained" || kind == "application-resumed";
                if (finish || lifecycle)
                {
                    Set(hud, "healing", true);
                    Set(hud, "healthAtHealStart", 100f);
                    Set(hud, "healEnd", Time.time - 1f);
                    if (lifecycle) Set(wall, "aiming", true);
                }
                if (kind.EndsWith("-paused", StringComparison.Ordinal) && !lifecycle)
                    Time.timeScale = 0f;
                if (kind.EndsWith("-motor-disabled", StringComparison.Ordinal)) motor.enabled = false;
                if (kind.EndsWith("-inactive", StringComparison.Ordinal)) actor.SetActive(false);
                if (kind == "start-disabled" || kind == "finish-disabled" || kind == "throw-disabled")
                    hud.enabled = false;
                if (kind == "wall-disabled") wall.enabled = false;
                if (kind.EndsWith("-dead", StringComparison.Ordinal)) Set(health, "dead", true);
                if (kind == "throw-cooldown") Set(hud, "nextThrow", Time.time + 10f);
                if (kind == "throw-empty") Set(hud, "fragGrenades", 0);

                bool passed;
                if (kind == "supply-cue")
                {
                    passed = CheckSupplyCue(hud, camera);
                }
                else if (kind.StartsWith("supply-", StringComparison.Ordinal))
                {
                    passed = CheckSupply(kind, hud, health, wall);
                }
                else if (kind.StartsWith("start-", StringComparison.Ordinal))
                {
                    Call(hud, "StartHealing");
                    passed = Get<bool>(hud, "healing") == (kind == "start-valid");
                }
                else if (finish)
                {
                    Call(hud, "UpdateHealing");
                    passed = !Get<bool>(hud, "healing") &&
                        Get<int>(hud, "medkits") == (kind == "finish-valid" ? 0 : 1) &&
                        Mathf.Approximately(health.CurrentHealth, kind == "finish-valid" ? 175f : 100f);
                }
                else if (lifecycle)
                {
                    bool keep = kind == "focus-retained" || kind == "application-resumed";
                    if (kind.StartsWith("focus-", StringComparison.Ordinal))
                        Call(hud, "OnApplicationFocus", keep);
                    else Call(hud, "OnApplicationPause", !keep);
                    passed = Get<bool>(hud, "healing") == keep && wall.Aiming == keep;
                }
                else if (kind.StartsWith("throw-", StringComparison.Ordinal))
                {
                    int grenades = Get<int>(hud, "fragGrenades");
                    hud.ThrowFrag();
                    passed = Get<int>(hud, "fragGrenades") == grenades;
                }
                else if (kind.StartsWith("aim-", StringComparison.Ordinal))
                {
                    wall.BeginAim();
                    passed = !wall.Aiming && wall.Count == 1;
                }
                else passed = wall.CanUse == (kind == "wall-valid");

                detail = "healing=" + Get<bool>(hud, "healing") + " medkits=" + Get<int>(hud, "medkits") +
                    " health=" + health.CurrentHealth + " grenades=" + Get<int>(hud, "fragGrenades") +
                    " wallAim=" + wall.Aiming + " backpack=" + Get<int>(hud, "backpackLevel") +
                    " kitCapacity=" + typeof(AarisOfflineTacticalHUD).GetProperty("MedkitCapacity", Private).GetValue(hud) +
                    " vest=" + health.VestDurability + " helmet=" + health.HelmetDurability;
                return passed;
            }
            finally
            {
                // Baseline forbidden throws can create a grenade. Delete only
                // objects from this isolated QA position, never world gameplay.
                foreach (var grenade in Object.FindObjectsByType<AarisOfflineFragGrenade>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if ((grenade.transform.position - Origin).sqrMagnitude < 16f)
                        Object.DestroyImmediate(grenade.gameObject);
                Object.DestroyImmediate(actor);
                Time.timeScale = 1f;
            }
        }
        private static bool CheckSupplyCue(AarisOfflineTacticalHUD hud, Camera camera)
        {
            var fixture = new GameObject("Temporary supply cue fixture");
            try
            {
                camera.transform.SetPositionAndRotation(Origin + Vector3.up, Quaternion.identity);
                camera.enabled = true;
                var sites = Get<System.Collections.IList>(hud, "activeMedicalSites");
                Type siteType = typeof(AarisOfflineTacticalHUD).GetNestedType("MedicalSite",
                    BindingFlags.NonPublic);
                Transform nearest = null, alternate = null;
                foreach (float distance in new[] { 5f, 3f })
                {
                    var root = new GameObject("Temporary supply candidate");
                    root.transform.SetParent(fixture.transform);
                    root.transform.position = Origin + new Vector3(distance == 5f ? 1.5f : 0f, 0f, distance);
                    object site = Activator.CreateInstance(siteType, true);
                    siteType.GetField("visual").SetValue(site, root);
                    sites.Add(site); // The default supply kind is Medkit.
                    if (distance == 5f) alternate = root.transform;
                    else nearest = root.transform;
                }

                Call(hud, "RefreshSupplyCue", Origin);
                LineRenderer cue = Get<LineRenderer>(hud, "supplyCue");
                if (cue == null || !cue.enabled || Get<Transform>(hud, "supplyCueTarget") != nearest)
                    return false;

                var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                blocker.transform.SetParent(fixture.transform);
                blocker.transform.position = Origin + new Vector3(0f, .75f, 1.5f);
                blocker.transform.localScale = new Vector3(.4f, 1f, 1f);
                Physics.SyncTransforms();
                Set(hud, "nextSupplyCue", -1f);
                Call(hud, "RefreshSupplyCue", Origin);
                if (!cue.enabled || Get<Transform>(hud, "supplyCueTarget") != alternate) return false;

                blocker.transform.localScale = Vector3.one;
                Physics.SyncTransforms();
                Set(hud, "nextSupplyCue", -1f);
                Call(hud, "RefreshSupplyCue", Origin);
                if (cue.enabled) return false;

                blocker.SetActive(false);
                Physics.SyncTransforms();
                Set(hud, "nextSupplyCue", -1f);
                Call(hud, "RefreshSupplyCue", Origin);
                if (!cue.enabled || Get<LineRenderer>(hud, "supplyCue") != cue ||
                    hud.GetComponentsInChildren<LineRenderer>(true).Length != 1) return false;
                Call(hud, "OnApplicationFocus", false);
                return !cue.enabled;
            }
            finally
            {
                Object.DestroyImmediate(fixture);
            }
        }

        private static bool CheckSupply(string check, AarisOfflineTacticalHUD hud,
            AarisOfflineHealth health, AarisOfflineGlooWall wall)
        {
            Type type = typeof(AarisOfflineTacticalHUD);
            MethodInfo canReceive = type.GetMethod("CanReceiveSupply", Private);
            MethodInfo collect = type.GetMethod("CollectSupply", Private);
            Type kind = canReceive.GetParameters()[0].ParameterType;
            string name;
            switch (check)
            {
                case "supply-backpack": name = "Backpack"; break;
                case "supply-carrier": name = "VestKit"; break;
                case "supply-wall": name = "GlooCanister"; break;
                default: name = "FragPickup"; break;
            }
            switch (name)
            {
                case "Backpack": Set(hud, "medkits", 4); break;
                case "GlooCanister":
                    if (wall.Count != 1) return false;
                    for (int count = 2; count <= 6; count++)
                        if (!(bool)collect.Invoke(hud, new[] { Enum.Parse(kind, name) }) || wall.Count != count)
                            return false;
                    wall.ResetForNewMatch();
                    if (wall.Count != 1) return false;
                    Set(wall, "carriedWalls", 14);
                    break;
                case "FragPickup": Set(hud, "fragGrenades", 9); break;
            }

            Type geometry = type.Assembly.GetType("Aaris.MapReview.AarisSupplyGeometry");
            var create = geometry.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
            object[] args = { Enum.Parse(kind, name) };
            GameObject item = (GameObject)create.Invoke(null, args);
            try
            {
                Mesh mesh = item != null ? item.GetComponent<MeshFilter>().sharedMesh : null;
                if (mesh == null || mesh.subMeshCount != 1 || mesh.bounds.min.y < -.001f ||
                    item.GetComponent<MeshRenderer>().sharedMaterial == null ||
                    item.GetComponentsInChildren<Collider>().Length > 0)
                    return false;
                if (name == "Backpack") return CheckBackpackUpgrades(hud, args[0]);
                float helmetBefore = health.HelmetDurability, vestBefore = health.VestDurability;
                if (!(bool)canReceive.Invoke(hud, args) || !(bool)collect.Invoke(hud, args))
                    return false;
                switch (name)
                {
                    case "VestKit":
                        return Get<int>(hud, "medkits") == 1 && health.VestDurability > vestBefore &&
                            Mathf.Approximately(health.HelmetDurability, helmetBefore) &&
                            !(bool)canReceive.Invoke(hud, args) && !(bool)collect.Invoke(hud, args);
                    case "GlooCanister":
                        return wall.Count == 15 && !(bool)canReceive.Invoke(hud, args);
                    default:
                        return Get<int>(hud, "fragGrenades") == 10 && !(bool)canReceive.Invoke(hud, args);
                }
            }
            finally
            {
                if (item != null) Object.DestroyImmediate(item);
            }
        }
        private static bool CheckBackpackUpgrades(AarisOfflineTacticalHUD hud, object supplyKind)
        {
            Type type = typeof(AarisOfflineTacticalHUD);
            Type siteType = type.GetNestedType("MedicalSite", BindingFlags.NonPublic);
            MethodInfo receive = type.GetMethod("CanReceiveSite", Private);
            MethodInfo pickup = type.GetMethod("TransferSupply", Private);
            var live = (System.Collections.IList)type.GetField("activeMedicalSites", Private).GetValue(hud);
            int authoredCapacity = Get<int>(hud, "maxMedkits");
            for (int level = 1; level <= 2; level++)
            {
                object site = Activator.CreateInstance(siteType, true);
                siteType.GetField("kind").SetValue(site, supplyKind);
                siteType.GetField("level").SetValue(site, level);
                if (!(bool)receive.Invoke(hud, new[] { site })) return false;
                int index = live.Add(site);
                if (!(bool)pickup.Invoke(hud, new object[] { index }) ||
                    (bool)receive.Invoke(hud, new[] { site }) ||
                    Get<int>(hud, "backpackLevel") != level ||
                    (int)type.GetProperty("MedkitCapacity", Private).GetValue(hud) != authoredCapacity + 3 * level ||
                    Get<int>(hud, "medkits") != 4) return false;
            }
            MethodInfo transfer = type.GetMethod("AddDeathCrateMedkits", Private);
            int capacity = authoredCapacity + 6;
            return (int)transfer.Invoke(hud, new object[] { capacity + 10 }) == capacity - 4 &&
                (int)transfer.Invoke(hud, new object[] { 1 }) == 0 &&
                (int)transfer.Invoke(hud, new object[] { -1 }) == 0 &&
                Get<int>(hud, "medkits") == capacity;
        }
    }
}
#endif
