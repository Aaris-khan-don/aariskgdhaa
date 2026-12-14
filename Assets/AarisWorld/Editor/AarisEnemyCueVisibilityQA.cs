#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Production enemy HUD with native camera projection and physical/streamed
    /// cover in disposable Edit Mode objects. No Play transition or scene save.
    /// </summary>
    public static class AarisEnemyCueVisibilityQA
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly Vector3 Origin = new Vector3(10000f, 10000f, 10000f);
        private static readonly Type RivalType = typeof(AarisOfflineBRDirector).Assembly.GetType(
            "Aaris.MapReview.AarisOfflineRival", true);
        private static StringBuilder report;
        private static int checks;

        [MenuItem("Aaris/CI/Verify live enemy directions and streamed cover")]
        public static void Run()
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            checks = 0;
            bool passed = false;
            float previousTimeScale = Time.timeScale;
            Scene original = SceneManager.GetActiveScene(), temporary = default;
            var active = typeof(AarisOfflineBRDirector).GetField("activeDirector", Static);
            object previous = active.GetValue(null);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                bool emptyBatch = Application.isBatchMode && string.IsNullOrEmpty(original.path) &&
                    original.rootCount == 0;
                if (!emptyBatch)
                {
                    temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    SceneManager.SetActiveScene(temporary);
                }
                Time.timeScale = 1f;
                Verify(active);
                passed = true;
            }
            catch (Exception ex)
            {
                report.AppendLine("FAIL " + ex.GetType().Name + " " + ex.Message);
                if (ex.InnerException != null) report.AppendLine("CAUSE " + ex.InnerException.Message);
            }
            finally
            {
                Time.timeScale = previousTimeScale;
                active.SetValue(null, previous);
                if (original.IsValid() && original.isLoaded) SceneManager.SetActiveScene(original);
                if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
            }
            report.AppendLine("RESULT=" + (passed ? "PASS" : "FAIL"));
            report.AppendLine("SCOPE=Native Edit Mode physics and HUD state; no rendered screenshot or handset FPS claim.");
            string folder = Path.Combine(Path.GetTempPath(), "aaris-enemy-cue-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
            Debug.Log(report.ToString());
            if (passed) Debug.Log("AARIS_ENEMY_CUE_NATIVE_PASS checks=" + checks);
            if (Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
        }

        private static void Verify(FieldInfo active)
        {
            var root = new GameObject("Temporary enemy cue QA");
            try
            {
                GameObject player = Child(root.transform, "Player", Origin);
                player.layer = 8;
                var health = Health(player);
                var end = player.AddComponent<AarisOfflineMatchEnd>();
                var motor = player.AddComponent<AarisThirdPersonPlayer>();
                var hud = player.AddComponent<AarisTacticalAwareness>();
                var camera = Child(root.transform, "Camera", Origin + new Vector3(0f, 1.2f, -5f))
                    .AddComponent<Camera>();
                camera.transform.LookAt(Origin + new Vector3(0f, 1f, 20f));
                camera.aspect = 16f / 9f;
                camera.pixelRect = new Rect(0f, 0f, 1280f, 720f);
                Set(motor, "followCamera", camera);
                Set(hud, "motor", motor); Set(hud, "health", health); Set(hud, "matchEnd", end);
                var ui = new GameObject("Cue canvas", typeof(RectTransform), typeof(Canvas));
                ui.transform.SetParent(root.transform, false);
                ui.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                var safe = new GameObject("Cue safe area", typeof(RectTransform)).GetComponent<RectTransform>();
                safe.SetParent(ui.transform, false);
                safe.anchorMin = safe.anchorMax = Vector2.one * .5f;
                safe.sizeDelta = new Vector2(1280f, 720f);
                Set(hud, "safeRoot", safe);
                Call(hud, "BuildEnemyCues");
                Canvas.ForceUpdateCanvases();
                var cues = (RectTransform[])Get(hud, "enemyCues");
                var ranges = (Text[])Get(hud, "enemyRanges");
                var layer = (RectTransform)Get(hud, "enemyLayer");

                var director = Child(root.transform, "Director", Origin).AddComponent<AarisOfflineBRDirector>();
                Set(director, "player", player.transform); Set(director, "playerHealth", health);
                Set(director, "matchEnd", end); Set(director, "started", true);
                active.SetValue(null, director);
                Component a = Rival(root.transform, Origin + new Vector3(0f, 0f, 20f));
                Component b = Rival(root.transform, Origin + new Vector3(10f, 0f, 100f));
                var roster = (Array)Get(director, "rivals");
                roster.SetValue(a, 0); roster.SetValue(b, 1);
                Physics.SyncTransforms();
                Check(Visible(hud, true, camera, player.transform.position, a, director),
                    "Native open view admits a live shooter");

                var wallObject = Child(root.transform, "Streamable wall", Origin + new Vector3(0f, 1f, 10f));
                var wall = wallObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(4f, 3f, .3f);
                Physics.SyncTransforms();
                Check(!Visible(hud, true, camera, player.transform.position, a, director),
                    "Real physical wall blocks live tracking");
                var grid = IndexWall(director.gameObject, wall, player.transform.position);
                Set(director, "nearbyColliders", grid);
                wall.enabled = false;
                ((bool[])Get(grid, "disabledByStreaming"))[0] = true;
                Physics.SyncTransforms();
                Check(!Visible(hud, true, camera, player.transform.position, a, director) && !wall.enabled,
                    "Pending nearby streamed wall blocks tracking without activating PhysX");
                wallObject.SetActive(false);
                Physics.SyncTransforms();
                Check(Visible(hud, true, camera, player.transform.position, a, director),
                    "Removing cover restores a real live position");

                // Fill the regular radar with stronger close footsteps. Real
                // gunfire must still reach both independent ENEMY slots.
                a.transform.position = Origin + new Vector3(-10f, 0f, 100f);
                object sounds = Get(hud, "sounds");
                for (int i = 0; i < 24; i++)
                    Push(sounds, AarisTacticalSoundKind.Footstep, player.transform.position, player.transform.position, 200 + i);
                Check(!Push(sounds, AarisTacticalSoundKind.Gunfire, a.transform.position + Vector3.up,
                    player.transform.position, 1) &&
                    !Push(sounds, AarisTacticalSoundKind.Gunfire, b.transform.position + Vector3.up,
                    player.transform.position, 2), "Fixture saturated the radar without evicting close steps");
                Set(hud, "nextEnemySightAt", -1f);
                Physics.SyncTransforms(); Call(hud, "DrawEnemyCues", 0f);
                Check(layer.gameObject.activeSelf && cues[0].gameObject.activeSelf && cues[1].gameObject.activeSelf &&
                    ranges[0].text != "FIRE" && ranges[1].text != "FIRE",
                    "Two live ENEMY labels survive a saturated radar");
                Check(Mathf.Abs(cues[0].anchoredPosition.y - cues[1].anchoredPosition.y) >= 31f ||
                    Mathf.Abs(cues[0].anchoredPosition.x - cues[1].anchoredPosition.x) >= 127f,
                    "The two labels remain separated");

                int before = (int)Get(grid, "probeQuery");
                Vector2 beforePosition = cues[0].anchoredPosition;
                Set(hud, "nextEnemySightAt", Time.time + 100f);
                b.transform.position += Vector3.right * .5f;
                Call(hud, "DrawEnemyCues", 0f);
                Check((int)Get(grid, "probeQuery") == before && ranges[0].text != "FIRE" &&
                    (cues[0].anchoredPosition - beforePosition).sqrMagnitude > .001f,
                    "Between sight samples the real cue follows motion without another cover query");

                wallObject.SetActive(true);
                Physics.SyncTransforms(); Set(hud, "nextEnemySightAt", -1f);
                Call(hud, "DrawEnemyCues", 0f);
                Vector2 rememberedBearing = cues[0].anchoredPosition;
                bool returnedToSound = ranges[0].text == "FIRE" && ranges[1].text == "FIRE";
                var shots = (AarisTacticalSoundEvent[])Get(sounds, "shots");
                Call(hud, "PlaceEnemyCue", 0, camera, player.transform.position, shots[0].Position, 0f, false);
                Check(returnedToSound &&
                    (rememberedBearing - cues[0].anchoredPosition).sqrMagnitude < .001f && !wall.enabled,
                    "A later blocked sample returns to the last heard FIRE bearing");
                wallObject.SetActive(false);
                Physics.SyncTransforms(); Set(hud, "nextEnemySightAt", -1f);
                Call(hud, "DrawEnemyCues", 0f);
                Set(hud, "nextEnemySightAt", Time.time + 100f);
                b.transform.position += Vector3.right * 3f;
                Call(hud, "DrawEnemyCues", 0f);
                Check(ranges[0].text == "FIRE", "A teleport invalidates cached live sight immediately");
                Set((AarisOfflineHealth)Get(b, "health"), "dead", true);
                Call(hud, "DrawEnemyCues", 0f);
                Check(cues[0].gameObject.activeSelf && !cues[1].gameObject.activeSelf,
                    "Dead shooter releases its slot immediately");
                Set((AarisOfflineHealth)Get(a, "health"), "dead", true);
                Call(hud, "DrawEnemyCues", 0f);
                Check(!layer.gameObject.activeSelf, "Dead gunfire leaves no stale direction label");
                Set((AarisOfflineHealth)Get(a, "health"), "dead", false);
                Set((AarisOfflineHealth)Get(b, "health"), "dead", false);
                for (int i = 0; i < shots.Length; i++) shots[i].ExpiresAt = Time.time - 1f;
                Call(hud, "DrawEnemyCues", 0f);
                Check(!layer.gameObject.activeSelf, "Expired gunfire stays hidden for living shooters");

                VerifyPlacement(hud, camera, safe, cues, player.transform.position);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyPlacement(AarisTacticalAwareness hud, Camera camera,
            RectTransform safe, RectTransform[] cues, Vector3 listener)
        {
            var clear = typeof(AarisTacticalAwareness).GetMethod("ClearActionButtons", Static);
            foreach (float width in new[] { 832f, 920f, 960f, 1040f, 1120f, 1200f })
            {
                var area = new Rect(0, 0, width, 540f);
                Vector2 left = (Vector2)clear.Invoke(null, new object[] { new Vector2(240f - width * .5f, 4f), area });
                Check(left.x - 62f > 166f - width * .5f, "Left label clears sprint and fire " + width);
                Vector2 right = (Vector2)clear.Invoke(null, new object[] { new Vector2(width * .5f - 240f, -77f), area });
                Check(right.x + 62f < width * .5f - 369f || right.y + 42f < -72f,
                    "Right range text clears grenade control " + width);
                Check(right.x > 0f && left.x < 0f, "Clamped cues retain bearing " + width);
            }
            Vector2 limit = new Vector2(safe.rect.width * .5f - 152f, safe.rect.height * .5f - 148f);
            foreach (Vector3 offset in new[] { new Vector3(0f, 0f, 20f), new Vector3(300f, 0f, 20f),
                new Vector3(-300f, 0f, 20f), new Vector3(10f, 0f, -30f), new Vector3(-10f, 0f, -30f) })
            {
                Call(hud, "PlaceEnemyCue", 0, camera, listener, listener + offset, 0f, true);
                Vector2 at = cues[0].anchoredPosition;
                Check(Mathf.Abs(at.x) <= limit.x + .01f && Mathf.Abs(at.y) <= limit.y + .01f,
                    "Native projected cue stays in safe bounds " + offset);
                if (offset.z < 0f)
                    Check(Mathf.Sign(at.x) == Mathf.Sign(offset.x),
                        "Rear cue does not mirror left and right " + offset.x);
            }
        }

        private static AarisNearbyColliders IndexWall(GameObject owner, BoxCollider wall, Vector3 listener)
        {
            var grid = owner.AddComponent<AarisNearbyColliders>();
            Set(grid, "obstacles", new Collider[] { wall }); Set(grid, "worldBounds", new Bounds[1]);
            Set(grid, "localBoxBounds", new Bounds[1]); Set(grid, "worldToBox", new Matrix4x4[1]);
            Set(grid, "streamed", new bool[1]); Set(grid, "disabledByStreaming", new bool[1]);
            Set(grid, "probeVisited", new int[1]);
            Call(grid, "IndexCollider", 0); Set(grid, "indexReady", true);
            // Both ends are inside the normal active-radius shortcut. The
            // pending-activation overload must still inspect this disabled wall.
            Set(grid, "lastPosition", listener); Set(grid, "query", 1);
            return grid;
        }

        private static bool Visible(AarisTacticalAwareness hud, bool sample, Camera camera,
            Vector3 listener, Component rival, AarisOfflineBRDirector director)
        {
            object[] args = { 0, sample, camera, listener, rival, director, 180f, Vector3.zero };
            return (bool)Call(hud, "VisibleShooter", args);
        }
        private static bool Push(object sounds, AarisTacticalSoundKind kind, Vector3 position, Vector3 listener, int id) =>
            (bool)Call(sounds, "TryPush", kind, position, listener, id, false, Time.time);
        private static Component Rival(Transform parent, Vector3 position)
        {
            var actor = Child(parent, "Shooter", position);
            var rival = actor.AddComponent(RivalType);
            Set(rival, "health", Health(actor));
            Set(rival, "visualRoot", Child(actor.transform, "Loaded visual", position));
            var body = actor.AddComponent<BoxCollider>();
            body.center = Vector3.up; body.size = new Vector3(.5f, 1.8f, .5f);
            return rival;
        }
        private static AarisOfflineHealth Health(GameObject actor)
        { var health = actor.AddComponent<AarisOfflineHealth>(); Set(health, "current", 200f); return health; }
        private static GameObject Child(Transform parent, string name, Vector3 position)
        { var item = new GameObject(name); item.transform.SetParent(parent, false); item.transform.position = position; return item; }
        private static object Get(object owner, string field) => owner.GetType().GetField(field, Instance).GetValue(owner);
        private static void Set(object owner, string field, object value) => owner.GetType().GetField(field, Instance).SetValue(owner, value);
        private static object Call(object owner, string method, params object[] args) =>
            owner.GetType().GetMethod(method, Instance).Invoke(owner, args);
        private static void Check(bool pass, string label)
        {
            checks++; report.AppendLine((pass ? "PASS " : "FAIL ") + label);
            if (!pass) throw new InvalidOperationException(label);
        }
    }
}
#endif
