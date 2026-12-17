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
                Debug.Log("ROOM_LOOT_PASS saved=" + saved + " expansion=" + added + " placements=" + checks);
            }
            finally { Object.DestroyImmediate(root); }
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
                    checks++;
                }
                previous = points.ToArray();
            }
            return (previous.Length - 3) / 2;
        }
    }
}
#endif
