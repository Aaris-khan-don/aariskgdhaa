#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static object MakeRoomPlan(AarisArchitecturalTraversal route, string origin, uint seed)
        {
            var type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisRoomLoot", true);
            var layout = Call(type, "Create", route, origin, seed);
            Require(layout != null, "No room plan for " + origin);
            return layout;
        }

        private static void VerifyRegisteredRooms(AarisWeaponLootWorld world, AarisOfflineTacticalHUD hud)
        {
            var guns = (AarisWeaponSpec[])Read(world, "choices");
            var candidates = (Array)Read(world, "candidates");
            var gloo = new Dictionary<int, object>();
            foreach (object site in (System.Collections.IEnumerable)Read(hud, "medicalSites"))
            {
                int index = (int)Read(site, "compoundCandidate");
                if (index >= 0 && Read(site, "kind").ToString() == "GlooCanister") gloo.Add(index, site);
            }
            var used = new HashSet<int>();
            int saved = 0, added = 0;
            var plan = world.CompoundPlan;
            for (int i = 0; i < plan.HomeCount; i++)
            {
                var home = plan.GetHome(i);
                object layout = Call(world, "RoomsFor", home.Origin);
                if (layout == null) continue;
                var rooms = (Array)Read(layout, "rooms");
                if (home.IsRuntime) added += rooms.Length;
                else saved += rooms.Length;
                var roles = new HashSet<string>();
                string previous = null;
                foreach (object room in rooms)
                {
                    int index = (int)Read(room, "gunIndex");
                    Vector3 gun = (Vector3)Read(room, "gun"), wall = (Vector3)Read(room, "gloo");
                    object candidate = candidates.GetValue(index);
                    Require(used.Add(index) && guns[index] != null && guns[index].Valid &&
                        guns[index].category != "Pistol" && (string)Read(candidate, "origin") == home.Origin &&
                        new Vector3((float)Read(candidate, "x"), (float)Read(candidate, "y"),
                            (float)Read(candidate, "z")) == gun, "ROOM_PRIMARY_MISSING_" + home.Origin);
                    string id = guns[index].id;
                    Require(previous != id && (roles.Count >= 3 || roles.Add(id)),
                        "ROOM_PRIMARY_REPEAT_" + home.Origin);
                    previous = id;
                    Require(gloo.TryGetValue(index, out object site) && (Vector3)Read(site, "position") == wall &&
                        (Vector2)Read(site, "compoundOffset") == new Vector2(wall.x - gun.x, wall.z - gun.z) &&
                        (wall - gun).sqrMagnitude > 1f, "ROOM_GLOO_MISSING_" + home.Origin);
                }
            }
            Require(saved == 175 && added == world.RuntimeCompoundCount * 2 && gloo.Count == used.Count,
                "ROOM_REGISTRATION_MISMATCH_" + saved + "_" + added + "_" + gloo.Count);
            Debug.Log("ROOM_REGISTRATION_PASS saved=" + saved + " expansion=" + added + " pairs=" + used.Count);
        }

        // Run only in a disposable, hydrated -batchmode -nographics project.
        // Check the real island and all expansion prefabs at rotated test poses.
        public static void RunRoomLoot()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "BATCH_ONLY");
            EditorSceneManager.OpenScene("Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity");
            var houses = Object.FindObjectsByType<AarisArchitecturalTraversal>(FindObjectsSortMode.None);
            var catalog = Resources.Load<AarisExpansionCatalog>("AarisExpansion/AarisExpansionCatalog");
            var root = new GameObject("Temporary room loot checks");
            try
            {
                var world = root.AddComponent<AarisWeaponLootWorld>();
                var terrains = Terrain.activeTerrains;
                Require(terrains.Length == 4 && houses.Length == 83, "Unexpected authored home count");
                var expansion = new List<AarisArchitecturalTraversal>();
                foreach (var site in catalog.architectureSites)
                {
                    var building = Object.Instantiate(site.prefab,
                        new Vector3(-400f + expansion.Count * 40f, 450f, 100f),
                        Quaternion.Euler(0f, 37f * expansion.Count, 0f), root.transform);
                    expansion.Add(building.GetComponent<AarisArchitecturalTraversal>());
                }
                Physics.SyncTransforms();
                int saved = 0, added = 0, checks = 0;
                foreach (var home in houses) saved += VerifyRoomPoints(world, home, terrains, ref checks);
                foreach (var home in expansion) added += VerifyRoomPoints(world, home, terrains, ref checks);
                Require(saved == 175 && expansion.Count == 18 && added == 36,
                    "Room totals changed " + saved + "/" + added);
                VerifyRoomPriority(world, houses[0].GetComponent<MeshCollider>());
                Debug.Log("ROOM_LOOT_PASS saved=" + saved + " expansion=" + added + " placements=" + checks);
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static void VerifyRoomPriority(AarisWeaponLootWorld world, MeshCollider floor)
        {
            var type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisLootCandidate", true);
            var candidates = Array.CreateInstance(type, 5);
            var indices = (List<int>)Read(world, "nearbyCandidateIndices");
            for (int i = 0; i < candidates.Length; i++)
            {
                var c = Activator.CreateInstance(type);
                Set(c, "roomFloor", floor);
                // The first is directly overhead. The next two are consumed
                // and waiting on a floor probe. The fourth is already visible.
                Set(c, "x", i == 4 ? 3f : 0f);
                Set(c, "y", i == 0 ? 3f : 0f);
                candidates.SetValue(c, i);
                indices.Add(i);
            }
            Set(world, "candidates", candidates);
            Set(world, "consumed", new[] { false, true, false, false, false });
            Set(world, "nextCandidateProbeAt", new[] { 0f, 0f, 10f, 0f, 0f });
            var visuals = new AarisWeaponPickup[5];
            Set(world, "candidateVisuals", visuals);
            var active = (List<AarisWeaponPickup>)Read(world, "active");
            for (int j = 0; j < 40; j++)
            {
                var go = new GameObject("Room priority fixture");
                go.transform.SetParent(world.transform, false);
                go.transform.position = Vector3.right * (j < 4 ? 45f - j : 10f);
                var pickup = go.AddComponent<AarisWeaponPickup>();
                Set(pickup, "candidateIndex", j == 0 ? -1 : j);
                if (j == 1) Set(pickup, "reserved", true);
                if (j == 2) Set(world, "manualPickup", pickup);
                if (j == 3) visuals[3] = pickup;
                active.Add(pickup);
            }
            Require((int)Call(world, "PrioritizeRoom", Vector3.zero, 1f) == 4 &&
                indices[0] == 4, "NEAR_ROOM_LOST_PRIORITY");
            Require((int)Call(world, "FindRoomReplacement", Vector3.zero) == 3, "ROOM_EVICTION_UNSAFE");
            active[3].transform.position = Vector3.right * 24f;
            Require((int)Call(world, "FindRoomReplacement", Vector3.zero) == -1, "ROOM_EVICTED_NEARBY");
            Require((int)Call(world, "PrioritizeRoom", Vector3.zero, 11f) == 2,
                "ROOM_RETRY_LOST_PRIORITY");
        }

        private static int VerifyRoomPoints(AarisWeaponLootWorld world, AarisArchitecturalTraversal home,
            Terrain[] terrains, ref int checks)
        {
            var type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisLootCandidate", true);
            var c = Activator.CreateInstance(type);
            var floor = home.GetComponent<MeshCollider>();
            Set(c, "roomFloor", floor);
            Set(c, "kind", "indoor");
            Vector3[] previous = null;
            for (uint seed = 1; seed <= 8; seed++)
            {
                var plan = MakeRoomPlan(home, home.name, seed);
                var rooms = (Array)Read(plan, "rooms");
                var points = new List<Vector3>();
                foreach (object room in rooms)
                {
                    points.Add((Vector3)Read(room, "gun"));
                    points.Add((Vector3)Read(room, "gloo"));
                }
                points.Add((Vector3)Read(plan, "ammo"));
                points.Add((Vector3)Read(plan, "medical"));
                points.Add((Vector3)Read(plan, "armor"));
                for (int i = 0; i < points.Count; i++)
                {
                    var p = points[i];
                    if (previous != null) Require(p != previous[i], "Repeated placement " + home.name);
                    for (int j = 0; j < i; j++)
                        Require((p - points[j]).sqrMagnitude >= 1f, "Overlapping supplies " + home.name);
                    Set(c, "x", p.x); Set(c, "y", p.y); Set(c, "z", p.z);
                    object[] args = { c, terrains, default(Vector3), default(Vector3), 0f, 0f, false };
                    Require((bool)Call(world, "TryResolve", args) &&
                        ((Vector3)args[2] - p).sqrMagnitude < .01f,
                        "ROOM_FLOOR_FAIL " + home.name + " seed=" + seed + " item=" + i + " at " + p);
                    if (checks == 1) VerifyOccupiedRoomSlot(world, args, p);
                    checks++;
                }
                previous = points.ToArray();
            }
            return (previous.Length - 3) / 2;
        }

        private static void VerifyOccupiedRoomSlot(AarisWeaponLootWorld world, object[] args, Vector3 point)
        {
            var body = new GameObject("Early arrival at Gloo pickup");
            var other = new GameObject("Separate obstacle");
            try
            {
                body.transform.position = point;
                var capsule = body.AddComponent<CharacterController>();
                capsule.center = Vector3.up * .95f;
                capsule.height = 1.8f;
                capsule.radius = .3f;
                Physics.SyncTransforms();
                Require(!(bool)Call(world, "TryResolve", args), "UNRELATED_CAPSULE_IGNORED");
                Set(world, "player", body.transform);
                Require((bool)Call(world, "TryResolve", args), "PLAYER_BLOCKED_ROOM_PICKUP");
                other.transform.position = point + Vector3.up * .45f;
                other.AddComponent<BoxCollider>().size = Vector3.one * .25f;
                Physics.SyncTransforms();
                Require(!(bool)Call(world, "TryResolve", args), "PLAYER_MASKED_SECOND_BLOCKER");
            }
            finally
            {
                Set(world, "player", null);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(body);
            }
        }
    }
}
#endif
