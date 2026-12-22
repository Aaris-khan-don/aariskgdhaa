#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Actual Play Mode loot admission, saturation and allocation checks.</summary>
    [InitializeOnLoad]
    public static class AarisDeathCratePoolQA
    {
        private const string Session = "AarisDeathCratePoolQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "aaris-death-crate-pool-qa");
        private static GameObject root;
        private static AarisDeathCrateWorld crates;
        private static StringBuilder report;
        private static double started;
        private static bool runtimeError;
        private delegate void Spawn(Vector3 point, AarisWeaponSpec gun, int magazine, int reserve, int medkits, uint seed);
        private delegate int Supply(Vector3 point, AarisWeaponSpec gun, uint seed);
        private delegate Vector3 Ground(Vector3 point);

        static AarisDeathCratePoolQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            SessionState.SetInt(Session, 1);
        }

        private static object Read(object target, string name) =>
            target.GetType().GetField(name, Hidden).GetValue(target);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Hidden).Invoke(target, args);
        private static int Counter(string name) =>
            (int)typeof(AarisDeathCrateWorld).GetProperty(name, Hidden).GetValue(crates);
        private static void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static void Log(string message, string stack, LogType kind)
        {
            if (kind == LogType.Error || kind == LogType.Exception || kind == LogType.Assert)
                runtimeError = true;
        }

        private static void Tick()
        {
            int phase = SessionState.GetInt(Session, 0);
            if (phase == 0 || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (phase == 4)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetInt(Session, 0);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            try
            {
                if (phase == 1)
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    SessionState.SetInt(Session, 2);
                    EditorApplication.isPlaying = true;
                    return;
                }
                if (!EditorApplication.isPlaying || Time.frameCount < 3) return;
                if (phase == 2)
                {
                    report = new StringBuilder("UNITY=" + Application.unityVersion + "\nPLAY_MODE=true\n");
                    runtimeError = false;
                    Application.logMessageReceived += Log;
                    Time.timeScale = 1f;
                }
                if (phase == 2 || phase == 5)
                {
                    root = new GameObject("Unsaved death crate pool fixture");
                    // An occupied filter forces the shipped per-shell fallback.
                    if (phase == 5) root.AddComponent<MeshFilter>();
                    var floor = new GameObject("Stationary crate support");
                    floor.transform.SetParent(root.transform, false);
                    floor.transform.position = Vector3.down * .1f;
                    floor.AddComponent<BoxCollider>().size = new Vector3(160f, .2f, 160f);
                    var player = new GameObject("Pool observer");
                    player.transform.SetParent(root.transform, false);
                    crates = root.AddComponent<AarisDeathCrateWorld>();
                    Call(crates, "Bind", player.transform);
                    started = EditorApplication.timeSinceStartup;
                    SessionState.SetInt(Session, phase == 2 ? 3 : 6);
                    return;
                }
                bool ready = (bool)typeof(AarisDeathCrateWorld).GetProperty("Prewarmed", Hidden).GetValue(crates);
                if (!ready)
                {
                    if (EditorApplication.timeSinceStartup - started > 45d)
                        throw new InvalidOperationException("Crate prewarm did not finish in 45 seconds");
                    return;
                }
                VerifyPool(phase == 6);
                if (phase == 3)
                {
                    root.SetActive(false);
                    Object.DestroyImmediate(root);
                    SessionState.SetInt(Session, 5);
                    return;
                }
                Check(!runtimeError, "No Unity runtime errors in loot pool fixture");
                Finish(0);
            }
            catch (Exception error)
            {
                if (report == null) report = new StringBuilder();
                report.AppendLine("FAIL " + error.GetBaseException());
                Finish(1);
            }
        }

        private static void VerifyVisualOwners(IList drops, int expected)
        {
            var owners = (IList)Read(crates, "visualOwners");
            Call(crates, "LateUpdate");
            if (Read(crates, "crateBeams") != null)
            {
                Mesh beamMesh = root.GetComponent<MeshFilter>().sharedMesh;
                Check(root.GetComponent<MeshRenderer>().enabled == (expected > 0) &&
                    (expected == 0 || beamMesh.vertexCount == expected * 4),
                    "One batched beam strip per live owner, hidden when empty");
            }
            int visible = 0;
            foreach (object drop in drops)
            {
                var shell = (GameObject)Read(drop, "visual");
                if (shell == null) continue;
                if (!shell.activeSelf || (bool)Read(drop, "externalVisual") ||
                    visible >= owners.Count || !ReferenceEquals(owners[visible++], drop))
                    throw new InvalidOperationException("Crate shell order or ownership changed");
            }
            Check(visible == expected && (int)Read(crates, "liveVisuals") == visible,
                "Visible crate owners match logical order and count " + expected);
            for (int i = visible; i < owners.Count; i++)
                if (owners[i] != null) throw new InvalidOperationException("Stale crate owner");
        }

        private static void VerifyPool(bool forceFallback)
        {
            var spawn = (Spawn)Delegate.CreateDelegate(typeof(Spawn), crates,
                typeof(AarisDeathCrateWorld).GetMethod("Spawn", Hidden));
            var supply = (Supply)Delegate.CreateDelegate(typeof(Supply), crates,
                typeof(AarisDeathCrateWorld).GetMethod("SpawnSupply", Hidden));
            var ground = (Ground)Delegate.CreateDelegate(typeof(Ground), crates,
                typeof(AarisDeathCrateWorld).GetMethod("SnapToStationaryGround", Hidden));
            var drops = (IList)Read(crates, "drops");
            AarisWeaponSpec gun = AarisWeaponCatalog.Get("DMR");
            Check(gun != null && gun.Valid, "Real shipped DMR specification is available");
            bool batched = Read(crates, "crateBeams") != null;
            Check(!forceFallback || !batched, "Occupied filter preserves the fallback");
            Check((int)Read(crates, "prewarmedVisuals") == 16 &&
                root.GetComponentsInChildren<MeshRenderer>(true).Length == (batched ? 17 : 32),
                "Sixteen shells plus shared or individual beams exist before combat");
            report.AppendLine("BATCHED=" + batched);
            Check(((RaycastHit[])Read(crates, "spawnGroundHits")).Length == 256 &&
                ((RaycastHit[])Read(crates, "pickupHits")).Length == 256,
                "Death and pickup ray buffers are at their bounded capacity before combat");

            Physics.SyncTransforms();
            ground(Vector3.zero);
            // Warm the entry point and telemetry only; this distant empty
            // record admits no local renderer and is recycled before capture.
            spawn(Vector3.forward * 300f, null, 0, 0, 0, 1u);
            object warm = drops[0];
            drops.RemoveAt(0);
            Call(crates, "RecycleDrop", warm);
            int objectsBefore = root.GetComponentsInChildren<Transform>(true).Length;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                spawn(new Vector3((i % 10 - 5) * 3f, 0f, 10f + (i / 10) * 2f),
                    gun, 3, 17, i & 1, (uint)(42 + i));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            report.AppendLine("HUNDRED_DEATH_DISPATCH_GC_BYTES=" + allocated);
            Check(allocated == 0, "One hundred warmed real loot spawns allocate zero managed dispatch bytes");
            Check(drops.Count == 100 && (int)Read(crates, "liveVisuals") == 16 && Counter("PoolExhaustions") == 0,
                "One hundred deaths retain all logical loot within sixteen visible shells");
            object first = drops[0];
            Check(ReferenceEquals(Read(first, "gun"), gun) && (int)Read(first, "magazine") == 3 &&
                (int)Read(first, "looseAmmo") == 17 && (uint)Read(first, "spreadSeed") == 42u,
                "Inline death record preserves exact gun magazine reserve and spread seed");
            Check(root.GetComponentsInChildren<Transform>(true).Length == objectsBefore,
                "A hundred death events create no new native object hierarchy");
            int firstSupply = supply(Vector3.left * 18f, gun, 500u);
            int secondSupply = supply(Vector3.right * 18f, gun, 501u);
            Check(firstSupply != 0 && secondSupply != 0 && firstSupply != secondSupply &&
                drops.Count == 102 && Counter("PoolExhaustions") == 0,
                "Both real match supply records fit alongside all hundred rival records");
            before = GC.GetAllocatedBytesForCurrentThread();
            spawn(Vector3.forward, gun, 3, 17, 1, 999u);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(allocated == 0 && drops.Count == 102 && ReferenceEquals(first, drops[0]) &&
                Counter("PoolExhaustions") == 1,
                "Invalid excess producer neither expands memory nor erases existing loot");

            VerifyVisualOwners(drops, 16);
            // Slots 12 and 18 have equal squared distance at the cutoff.
            Check(Read(drops[12], "visual") == null && Read(drops[18], "visual") != null,
                "Equal distance eviction keeps the original logical order");
            // Travel out of range, then approach the last row. An older
            // record must sort before that row when it becomes nearest.
            Transform observer = (Transform)Read(crates, "player");
            void Poll(Vector3 point)
            {
                observer.position = point;
                typeof(AarisDeathCrateWorld).GetField("nextPoll", Hidden).SetValue(crates, 0f);
                Call(crates, "Update");
            }
            Poll(Vector3.forward * 200f);
            VerifyVisualOwners(drops, 0);
            Poll(Vector3.forward * 28f);
            VerifyVisualOwners(drops, 1);
            Poll(Vector3.forward * 10f);
            VerifyVisualOwners(drops, 2);
            Check(Read(drops[95], "visual") != null && Read(drops[5], "visual") != null,
                "Both selected rows retain their nearest shell");
            Call(crates, "ReleaseSupplyVisual", firstSupply);
            Poll(Vector3.left * 18f);
            VerifyVisualOwners(drops, 3);
            Call(crates, "RemoveSupply", firstSupply);
            VerifyVisualOwners(drops, 2);
            spawn(Vector3.left * 18f, gun, 3, 17, 0, 777u);
            VerifyVisualOwners(drops, 3);
            Check((uint)Read(drops[drops.Count - 1], "spreadSeed") == 777u,
                "A recycled supply joins the end as fresh rival loot");

            // PhysX NonAlloc is unordered when full. Exercise the exact hard
            // saturation path rather than letting RaycastAll allocate silently.
            for (int i = 0; i < 260; i++)
            {
                var support = new GameObject("Crowded support");
                support.transform.SetParent(root.transform, false);
                support.transform.position = new Vector3(500f, -.01f * i, 0f);
                support.AddComponent<BoxCollider>().size = new Vector3(2f, .004f, 2f);
            }
            Physics.SyncTransforms();
            Vector3 currentFoot = new Vector3(500f, .1f, 0f);
            before = GC.GetAllocatedBytesForCurrentThread();
            Vector3 preserved = ground(currentFoot);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(allocated == 0 && preserved == currentFoot && Counter("GroundQuerySaturations") == 1,
                "Saturated floor query preserves grounded position without allocating an All result");
            report.AppendLine("MEASUREMENT_SCOPE=managed event dispatch, not canvas rebuild or whole Android frame");
            VerifyArrival(spawn, gun, drops, observer);
            VerifyRemoteDeaths(spawn, supply, gun, drops, observer);
        }

        // All deaths happen outside the 115 m floor admission band. Drive at
        // 25 m/s, sample every 250 ms, then stop beside the newest crate.
        private static void VerifyArrival(Spawn spawn, AarisWeaponSpec gun, IList drops, Transform observer)
        {
            foreach (object item in drops) Call(crates, "RecycleDrop", item);
            drops.Clear();
            observer.position = Vector3.back * 150f;
            for (int i = 0; i < 48; ++i)
                spawn(new Vector3(50f + (i % 8) * 2f, 0f, -20f + (i / 8) * 2f),
                    gun, 3, 17, 0, (uint)i);
            spawn(new Vector3(0f, .15f, 1f), gun, 3, 17, 0, 900u);
            object target = drops[48];
            int pending = drops.Count;
            var poll = typeof(AarisDeathCrateWorld).GetField("nextPoll", Hidden);
            int wait = -1;
            for (int tick = -20; tick <= 25; ++tick)
            {
                observer.position = Vector3.forward * (Mathf.Min(tick, 0) * 6.25f);
                poll.SetValue(crates, 0f);
                Call(crates, "Update");
                int remaining = 0;
                foreach (object item in drops)
                    if ((bool)Read(item, "pendingGroundSnap")) ++remaining;
                if (pending - remaining > 2) throw new InvalidOperationException("Exceeded two floor probes");
                pending = remaining;
                if (tick < 0 || wait >= 0) continue;
                if (ReferenceEquals(Call(crates, "Nearest", observer.position, 2.55f, true, 0, false), target))
                    wait = tick;
            }
            report.AppendLine("ARRIVAL_WAIT_POLLS=" + wait);
            Check(wait == 0 && pending == 0 && Read(target, "visual") != null &&
                Mathf.Abs(((Vector3)Read(target, "position")).y) < .001f,
                "Nearest loot is grounded and reachable on arrival without starving older drops");
            VerifyVisualOwners(drops, 16);
        }

        private static void VerifyRemoteDeaths(Spawn spawn, Supply supply, AarisWeaponSpec gun,
            IList drops, Transform observer)
        {
            var hasPickup = typeof(AarisDeathCrateWorld).GetMethod("HasPickupNear",
                BindingFlags.NonPublic | BindingFlags.Static);
            bool OpenShown() => (bool)hasPickup.Invoke(null, new object[] { observer });
            // The observer has no weapon inventory. Use real equippable armor
            // to exercise the actionable PICK cache across the 2.55 m edge.
            observer.gameObject.AddComponent<AarisOfflineHealth>();
            supply(observer.position + Vector3.forward * 2.7f, gun, 991u);
            Call(crates, "Update");
            Check(!OpenShown(), "Supply starts outside pickup reach");

            object forwardSupply = drops[drops.Count - 1];
            // Hold the clock fixed. Neither distant kills nor crossing
            // the pickup boundary should restart the world scan.
            var poll = typeof(AarisDeathCrateWorld).GetField("nextPoll", Hidden);
            float deadline = (float)poll.GetValue(crates);
            int start = drops.Count, wakes = 0;
            for (int i = 0; i < 8; ++i)
            {
                spawn(observer.position + Vector3.right * (150f + i), gun, 3, 17, 0, (uint)i);
                if ((float)poll.GetValue(crates) != deadline) ++wakes;
                Call(crates, "Update");
            }
            observer.position += Vector3.forward * .2f;
            Call(crates, "Update");
            bool ready = OpenShown();
            report.AppendLine("REMOTE_SCAN_WAKES=" + wakes + " PICK_ON_TIME=" + ready);
            Check(wakes == 0 && ready && (float)poll.GetValue(crates) == deadline &&
                (bool)Read(forwardSupply, "insidePickupRadius"),
                "PICK wakes on approach without restarting the world scan");

            // Movement can finish after Update, before the HUD reads the
            // prompt. Do not steal the next ground item tap for a stale OPEN.
            observer.position -= Vector3.forward * .2f;
            Check(!OpenShown() && (float)poll.GetValue(crates) == deadline,
                "Leaving reach releases OPEN in the same HUD frame");
            observer.position += Vector3.forward * .2f;
            Check(OpenShown() && (float)poll.GetValue(crates) == deadline,
                "Returning before the next poll restores OPEN");

            observer.position -= Vector3.forward * .2f;

            // The nearest crate at poll time need not be the first one
            // the player reaches. Hold the world clock fixed for both turns.
            Vector3 origin = observer.position;
            int side = supply(origin + Vector3.right * 2.6f, gun, 992u);
            Call(crates, "Update");
            deadline = (float)poll.GetValue(crates);
            Check(side != 0 && !OpenShown(), "Both approaches start outside reach");
            observer.position = origin + Vector3.forward * .2f;
            Check(OpenShown() && (float)poll.GetValue(crates) == deadline,
                "OPEN follows the first crossing even when a closer crate is off to the side");
            observer.position = origin;
            Check(!OpenShown(), "Exiting one approach restores the floor prompt");
            observer.position = origin + Vector3.right * .1f;
            Check(OpenShown() && (float)poll.GetValue(crates) == deadline,
                "Changing direction keeps the other approach before the next poll");
            observer.position = origin;
            Check(!OpenShown(), "Leaving the second crate also releases OPEN");

            observer.position = origin + new Vector3(.2f, 0f, .4f);
            poll.SetValue(crates, 0f);
            Call(crates, "Update");
            deadline = (float)poll.GetValue(crates);
            Check(OpenShown() && ReferenceEquals(Read(crates, "cachedPickupNear"), forwardSupply),
                "Both supplies in reach with forward supply nearest");
            observer.position = origin;
            Check(!OpenShown(), "One step leaves both supplies");
            observer.position = origin + Vector3.right * .1f;
            Check(OpenShown() && (float)poll.GetValue(crates) == deadline,
                "Returning to the other supply after a joint exit restores OPEN");
            observer.position = origin;
            Call(crates, "RemoveSupply", side);

            // A failed entry must not schedule a physics retry every frame.
            var wall = new GameObject("Pickup cover");
            wall.transform.SetParent(root.transform, false);
            wall.transform.position = observer.position + new Vector3(0f, .8f, 1.5f);
            wall.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, .1f);
            Physics.SyncTransforms();
            poll.SetValue(crates, 0f);
            Call(crates, "Update");
            deadline = (float)poll.GetValue(crates);
            Check(!(bool)Read(forwardSupply, "insidePickupRadius"), "Watching supply just beyond reach");
            observer.position += Vector3.forward * .2f;
            Call(crates, "Update");
            Check(!OpenShown() && (bool)Read(forwardSupply, "insidePickupRadius"),
                "Covered pickup remains blocked until the normal poll");
            wall.SetActive(false);
            Physics.SyncTransforms();
            Check(!OpenShown() && (float)poll.GetValue(crates) == deadline,
                "A second HUD read cannot retry a blocked entry");
            poll.SetValue(crates, 0f);
            Call(crates, "Update");
            Check(OpenShown(), "The next scheduled scan notices removed cover");

            spawn(observer.position + Vector3.forward * .5f, gun, 3, 17, 0, 990u);
            object nearby = drops[drops.Count - 1];
            Check((float)poll.GetValue(crates) == 0f && Read(nearby, "visual") != null &&
                ReferenceEquals(Call(crates, "Nearest", observer.position, 2.55f, true, 0, false), nearby),
                "Local death still wakes PICK with a reachable shell");
            observer.position += Vector3.right * 150f;
            Call(crates, "Update");
            Check(!(bool)Read(drops[start], "pendingGroundSnap") &&
                !(bool)Read(drops[start + 1], "pendingGroundSnap") &&
                (bool)Read(drops[start + 2], "pendingGroundSnap"),
                "Arrival still admits the nearest two deferred floors");
        }

        private static void Finish(int exit)
        {
            Application.logMessageReceived -= Log;
            if (root != null) { root.SetActive(false); Object.DestroyImmediate(root); }
            crates = null;
            Directory.CreateDirectory(Folder);
            report.AppendLine("RESULT=" + (exit == 0 ? "PASS" : "FAIL"));
            File.WriteAllText(Path.Combine(Folder, "report.txt"), report.ToString());
            SessionState.SetInt(Session + "Exit", exit);
            SessionState.SetInt(Session, 4);
            EditorApplication.isPlaying = false;
        }
    }
}
#endif
