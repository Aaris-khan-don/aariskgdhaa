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
        private const int SavedRooms = 175 + 5; // House rooms and five accessible landmark packs.
        private static readonly Dictionary<(string, int), (string id, Vector3 gun, Vector3 wall)> previousRooms =
            new Dictionary<(string, int), (string, Vector3, Vector3)>();
        private static object expansionReplay;
        private static object NewRoomHistory() => Activator.CreateInstance(
            typeof(AarisCompoundLootPlan).GetNestedType("RoomHistory", System.Reflection.BindingFlags.NonPublic), true);

        private static void VerifyRoomRematch(AarisWeaponLootWorld world)
        {
            if (report.completedRestarts == 0)
            {
                previousRooms.Clear();
                expansionReplay = NewRoomHistory();
            }
            var plan = world.CompoundPlan;
            var guns = (AarisWeaponSpec[])Read(world, "choices");
            int count = 0, changed = 0;
            for (int i = 0; i < plan.AuthoredHomeCount; i++)
            {
                string origin = plan.GetHome(i).Origin;
                object layout = Call(world, "RoomsFor", origin);
                if (layout == null) continue;
                int address = 0;
                foreach (object room in (Array)Read(layout, "rooms"))
                {
                    var key = (origin, address++);
                    var id = guns[(int)Read(room, "gunIndex")].id;
                    var gun = (Vector3)Read(room, "gun");
                    var wall = (Vector3)Read(room, "gloo");
                    if (previousRooms.TryGetValue(key, out var prior))
                    {
                        Require(id != prior.id, "REPEATED_ROOM_PRIMARY_" + origin);
                        if ((gun - prior.gun).sqrMagnitude >= 1.2f * 1.2f &&
                            (wall - prior.wall).sqrMagnitude >= 1.2f * 1.2f) changed++;
                    }
                    previousRooms[key] = (id, gun, wall);
                    count++;
                }
            }
            Check(count == SavedRooms && (report.completedRestarts == 0 || changed == count),
                "Each original room rolls a fresh gun and separate canister positions on rematch",
                "rooms=" + count + " moved=" + changed);
        }

        private static object MakeRoomPlan(AarisArchitecturalTraversal route, string origin, uint seed, object history)
        {
            var type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisRoomLoot", true);
            var layout = Call(type, "Create", route, origin, seed, history);
            Require(layout != null, "No room plan for " + origin);
            return layout;
        }

        private static void VerifyRegisteredRooms(AarisWeaponLootWorld world, AarisOfflineTacticalHUD hud)
        {
            var guns = (AarisWeaponSpec[])Read(world, "choices");
            var candidates = (Array)Read(world, "candidates");
            var gloo = new Dictionary<int, object>();
            var rooftop = new Dictionary<int, object>();
            foreach (object site in (System.Collections.IEnumerable)Read(hud, "medicalSites"))
            {
                int index = (int)Read(site, "compoundCandidate");
                if (index < 0) continue;
                if ((bool)Read(site, "rooftop")) rooftop.Add(index, site);
                else if (Read(site, "kind").ToString() == "GlooCanister") gloo.Add(index, site);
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
                if ((bool)Read(layout, "hasRoof"))
                {
                    int roofIndex = (int)Read(layout, "roofIndex");
                    Require(roofIndex >= 0 && rooftop.TryGetValue(roofIndex, out var refill) &&
                        Read(refill, "kind").Equals(Read(layout, "roofSupply")) &&
                        (Vector3)Read(refill, "position") == (Vector3)Read(layout, "roofStock") &&
                        rooftop.Remove(roofIndex), "MISSING_ROOF_STOCK_" + home.Origin);
                }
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
                    Require(previous != id && roles.Add(id),
                        "ROOM_PRIMARY_REPEAT_" + home.Origin);
                    previous = id;
                    Require(gloo.TryGetValue(index, out object site) && (Vector3)Read(site, "position") == wall &&
                        (Vector2)Read(site, "compoundOffset") == new Vector2(wall.x - gun.x, wall.z - gun.z) &&
                        (wall - gun).sqrMagnitude >= 2.499f * 2.499f, "ROOM_GLOO_MISSING_" + home.Origin);
                }
            }
            Require(saved == SavedRooms && added == world.RuntimeCompoundCount * 2 &&
                gloo.Count == used.Count && rooftop.Count == 0,
                "ROOM_REGISTRATION_MISMATCH_" + saved + "_" + added + "_" + gloo.Count);
            VerifyLootGrid(world);
            Debug.Log("ROOM_REGISTRATION_PASS saved=" + saved + " expansion=" + added + " pairs=" + used.Count);
        }

        // Compare the live mobile grid (including late room receipts) against
        // every selected address, including the cells on negative coordinates.
        private static void VerifyLootGrid(AarisWeaponLootWorld world)
        {
            var choices = (AarisWeaponSpec[])Read(world, "choices");
            var candidates = (Array)Read(world, "candidates");
            var links = (int[])Read(world, "nextInCell");
            var cells = (System.Collections.IDictionary)Read(world, "candidateCells");
            var visited = new HashSet<int>();
            foreach (System.Collections.DictionaryEntry pair in cells)
            {
                var ends = ((int first, int last))pair.Value;
                int tail = -1;
                for (int i = ends.first; i >= 0; i = links[i])
                {
                    Require(i < choices.Length && choices[i] != null && visited.Add(i),
                        "DUPLICATE_OR_EMPTY_GRID_ADDRESS");
                    object slot = candidates.GetValue(i);
                    int x = Mathf.FloorToInt((float)Read(slot, "x") / 64f);
                    int z = Mathf.FloorToInt((float)Read(slot, "z") / 64f);
                    Require((((long)x << 32) ^ (uint)z) == (long)pair.Key, "WRONG_LOOT_CELL");
                    tail = i;
                }
                Require(tail == ends.last && links[tail] == -1, "INVALID_CELL_TAIL");
            }
            for (int i = 0; i < choices.Length; i++)
                Require((choices[i] != null) == visited.Contains(i), "PLANNED_WEAPON_MISSING_FROM_GRID");
            Debug.Log("ROOM_GRID_PASS cells=" + cells.Count + " slots=" + visited.Count);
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
                int saved = 0, added = 0, checks = 0, swaps = 0;
                int rolls = Environment.GetEnvironmentVariable("AARIS_EXTENDED_ROOMS") == "1" ? 256 : 32;
                foreach (var home in houses) saved += VerifyRoomPoints(world, home, terrains, rolls, ref checks, ref swaps);
                foreach (var home in expansion) added += VerifyRoomPoints(world, home, terrains, rolls, ref checks, ref swaps);
                Require(saved == 175 && expansion.Count == 18 && added == 36,
                    "Room totals changed " + saved + "/" + added);
                foreach (var rootCover in Object.FindObjectsByType<AarisChunkFallbackVisibility>(FindObjectsSortMode.None))
                {
                    if (!rootCover.name.StartsWith("__AarisPersistentCover_", StringComparison.Ordinal) ||
                        (!rootCover.name.Contains("_warehouse_loading_dock_") &&
                         !rootCover.name.EndsWith("_HanokVillage_01", StringComparison.Ordinal) &&
                         !rootCover.name.EndsWith("_lighthouse_01", StringComparison.Ordinal))) continue;
                    saved += VerifyRoomPoints(world, rootCover.GetComponent<MeshCollider>(), terrains, rolls,
                        ref checks, ref swaps);
                }
                Require(saved == SavedRooms, "Unexpected landmark count " + (saved - 175));
                VerifyRoomPriority(world, houses[0].GetComponent<MeshCollider>());
                VerifyRoomCanisterOrder(root);
                int pairs = (saved + added) * (rolls - 1);
                Debug.Log($"ROOM_VARIETY rolls={rolls} pairs={pairs} nearOtherSpot={swaps}");
                // Exact per-role separation is checked for every rematch.
                // Also catch mass gun/canister swaps in the narrow rooms.
                Require(swaps * 100 < pairs, "TOO_MANY_CROSS_ROLE_REPEATS");
                VerifySlicedPlanning(root);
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

        private static void VerifySlicedPlanning(GameObject root)
        {
            var host = new GameObject("Sliced weapon planning");
            host.transform.SetParent(root.transform);
            var world = host.AddComponent<AarisWeaponLootWorld>();
            var doc = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisLootDocument", true);
            var data = (Array)Read(Call(doc, "Load"), "candidates");
            var list = Activator.CreateInstance(typeof(List<>).MakeGenericType(data.GetType().GetElementType()),
                new object[] { data });
            Require(AarisWeaponCatalog.TryLoad(), "MISSING_WEAPON_CATALOG");
            Set(world, "matchSeed", 0xAABBCCDDu);
            Set(world, "rng", 0xAABBCCDDu);
            var layout = (System.Collections.IEnumerator)Call(world, "PrepareRoomLayouts", true);
            while (layout.MoveNext()) { }
            var steps = (System.Collections.IEnumerator)Call(world, "PlanMatch", list, true);
            int yields = 0, indexed = 0, batches = 0;
            while (steps.MoveNext())
            {
                Require(++yields < 40 && world.CompoundPlan == null &&
                    Read(world, "candidates") == null && Read(world, "choices") == null,
                    "PARTIAL_LOOT_PLAN_VISIBLE");
                if (!(Read(world, "nextInCell") is int[] links)) continue;
                var cells = (System.Collections.IDictionary)Read(world, "candidateCells");
                int total = 0;
                foreach (System.Collections.DictionaryEntry pair in cells)
                {
                    var ends = ((int first, int last))pair.Value;
                    for (int i = ends.first; i >= 0; i = links[i])
                        Require(++total <= links.Length, "LOOT_GRID_CYCLE");
                }
                Require(total >= indexed && total - indexed <= 256, "LOOT_GRID_BATCH_LIMIT");
                indexed = total;
                batches++;
                Require(!(bool)Call(world, "TryRoamLandmark", Vector3.zero, default(Vector3)),
                    "RIVAL_SAW_UNFINISHED_GRID");
            }
            Require(yields >= Mathf.CeilToInt(data.Length / 192f) && world.CompoundPlan.AuthoredHomeCount == 88 &&
                indexed > 0 && batches == Mathf.CeilToInt(((Array)Read(world, "choices")).Length / 256f),
                "UNBOUNDED_WEAPON_PLANNING");
            VerifyLootGrid(world);
            VerifyRoomArrival(world);
            VerifyHouseBonuses(world);
            Debug.Log("ROOM_PLANNING_PASS candidates=" + data.Length + " yields=" + yields);
        }

        private static void VerifyHouseBonuses(AarisWeaponLootWorld world)
        {
            var choices = (AarisWeaponSpec[])Read(world, "choices");
            var candidates = (Array)Read(world, "candidates");
            var allGuns = new HashSet<string>();
            int houses = 0, roofs = 0, extraGuns = 0, supplies = 0;
            for (int h = 0; h < world.CompoundPlan.HomeCount; h++)
            {
                var home = world.CompoundPlan.GetHome(h);
                var layout = Call(world, "RoomsFor", home.Origin);
                if (layout == null || Read(layout, "floor") is TerrainCollider) continue;
                houses++;
                var ids = new HashSet<string>();
                foreach (var room in (Array)Read(layout, "rooms"))
                    Require(ids.Add(choices[(int)Read(room, "gunIndex")].id), "Duplicate room weapon");
                int extra = (int)Read(layout, "extraIndex");
                if (extra >= 0)
                {
                    Require(ids.Add(choices[extra].id), "Duplicate entry weapon " + home.Origin);
                    var firstRoom = ((Array)Read(layout, "rooms")).GetValue(0);
                    int first = (int)Read(firstRoom, "gunIndex");
                    var entry = (Vector3)Read(firstRoom, "gloo");
                    var taken = (bool[])Read(world, "consumed");
                    Call(world, "CollectNearbyCandidateIndices", entry);
                    Require((bool)Call(world, "InPlayerRoom", extra, entry), "Bonus lost its room");
                    bool original = taken[first];
                    taken[first] = true;
                    try
                    {
                        Require((int)Call(world, "PrioritizeRoom", entry, 1f) == extra,
                            "Bonus lost its turn after first gun " + home.Origin);
                    }
                    finally { taken[first] = original; }
                    Require((int)Call(world, "PrioritizeRoom", entry, 1f) == first,
                        "Cached bonus displaced the primary " + home.Origin);
                    extraGuns++;
                }
                else if ((bool)Read(layout, "hasExtra")) supplies++;
                Require(ids.Count >= 2, "Missing second gun " + home.Origin);
                int roof = (int)Read(layout, "roofIndex");
                if ((bool)Read(layout, "hasRoof"))
                {
                    Require(roof >= 0 && (bool)Read(candidates.GetValue(roof), "rooftop") &&
                        ids.Add(choices[roof].id), "Missing or duplicate roof weapon " + home.Origin);
                    Vector3 p = (Vector3)Read(layout, "roofGun");
                    Require((bool)Call(world, "InPlayerRoom", roof, (Vector3)Read(layout, "roofStock")) &&
                        !(bool)Call(world, "InPlayerRoom", roof, (Vector3)Read(layout, "ammo")),
                        "Roof selection crossed a floor " + home.Origin);
                    Call(world, "CollectNearbyCandidateIndices", p);
                    Require((int)Call(world, "PrioritizeRoom", p, 1f) == roof, "Roof lost arrival priority");
                    roofs++;
                }
                allGuns.UnionWith(ids);
            }
            Require(houses == 83 && roofs == 12 && extraGuns > 0 && supplies > 0 &&
                allGuns.Count == 7, "House bonus coverage " + houses + "/" + roofs + "/" + allGuns.Count);
            Debug.Log($"HOUSE_PACKS homes={houses} roofGuns={roofs} bonusGuns={extraGuns} bonusSupplies={supplies} weaponTypes={allGuns.Count}");
        }

        // At either end of the pair, with no visual yet, check which
        // candidate actually gets the next slot in the two production scans.
        private static void VerifyRoomArrival(AarisWeaponLootWorld world)
        {
            var child = new GameObject("Room arrival order");
            child.SetActive(false);
            child.transform.SetParent(world.transform);
            var hud = child.AddComponent<AarisOfflineTacticalHUD>();
            Set(hud, "compoundLootWorld", world);
            Call(hud, "PrepareMedicalSites");
            Require((bool)Read(hud, "medicalSitesLoaded"), "MISSING_SUPPLY_GRID");
            var sites = (System.Collections.IList)Read(hud, "medicalSites");
            var grid = Read(hud, "medicalSiteIndex");
            var plan = world.CompoundPlan;
            int count = 0, guns = 0, walls = 0, wrongFloor = 0, roofStock = 0;
            for (int h = 0; h < plan.AuthoredHomeCount; h++)
            {
                var home = plan.GetHome(h);
                var layout = Call(world, "RoomsFor", home.Origin);
                if (layout == null) continue;
                if ((bool)Read(layout, "hasRoof"))
                {
                    Vector3 p = (Vector3)Read(layout, "roofGun");
                    Call(hud, "RefreshMedicalCandidates", p);
                    int n = (int)Read(hud, "medicalCandidateCount");
                    for (int cursor = 0; cursor < n; cursor += 48)
                        Call(hud, "PrioritizeRoomCanister", p, 1f, n, 48, 0);
                    int selected = (int)Read(hud, "firstCanisterOrdinal");
                    Require(selected >= 0, "NO_ROOF_STOCK_" + home.Origin);
                    object pack = sites[(int)Call(grid, "CandidateAt", selected)];
                    Require((bool)Read(pack, "rooftop") &&
                        (int)Read(pack, "compoundCandidate") == (int)Read(layout, "roofIndex") &&
                        (Vector3)Read(pack, "position") == (Vector3)Read(layout, "roofStock"),
                        "ANOTHER_FLOOR_WON_ROOF_" + home.Origin);
                    roofStock++;
                }
                foreach (object room in (Array)Read(layout, "rooms"))
                {
                    int index = (int)Read(room, "gunIndex");
                    Vector3 gun = (Vector3)Read(room, "gun"), gloo = (Vector3)Read(room, "gloo");
                    Call(world, "CollectNearbyCandidateIndices", gloo);
                    int first = (int)Call(world, "PrioritizeRoom", gloo, 1f);
                    if (first == index) guns++;
                    else if (first >= 0)
                    {
                        var slot = ((Array)Read(world, "candidates")).GetValue(first);
                        if (Mathf.Abs((float)Read(slot, "y") - gloo.y) > 1.8f) wrongFloor++;
                    }
                    Call(hud, "RefreshMedicalCandidates", gun);
                    int total = (int)Read(hud, "medicalCandidateCount");
                    Require(total > 0, "EMPTY_SUPPLY_GRID_CELL");
                    for (int cursor = 0; cursor < total; cursor += 48)
                        Call(hud, "PrioritizeRoomCanister", gun, 1f, total, 48, 0);
                    int ordinal = (int)Read(hud, "firstCanisterOrdinal");
                    if (ordinal >= 0)
                    {
                        object selected = sites[(int)Call(grid, "CandidateAt", ordinal)];
                        if ((int)Read(selected, "compoundCandidate") == index)
                        {
                            if (walls == 0) VerifyCanisterRetention(hud, selected, gun, gloo);
                            walls++;
                        }
                    }
                    count++;
                }
            }
            Debug.Log($"ROOM_ARRIVAL rooms={count} gunFirst={guns} wallFirst={walls} otherFloor={wrongFloor}");
            Require(roofStock == 12, "ROOF_STOCK_COUNT_" + roofStock);
            Debug.Log("ROOF_STOCK_PASS roofs=" + roofStock);
            Require(count == SavedRooms && guns == count && walls == count, "ANOTHER_ROOM_WON_ARRIVAL");
        }

        private static void VerifyCanisterRetention(AarisOfflineTacticalHUD hud, object local,
            Vector3 player, Vector3 position)
        {
            // All eight cases are nearer than the canister across the room.
            // It must get a slot, keep it through the next scan, then lose
            // priority when the player changes floors within the same cell.
            var pool = (System.Collections.IList)Read(hud, "activeMedicalSites");
            for (int i = 0; i < 8; i++)
            {
                var visual = new GameObject("Near case");
                visual.transform.SetParent(hud.transform);
                visual.transform.position = player + Vector3.right * (1.2f + i * .1f);
                var site = Activator.CreateInstance(local.GetType());
                Set(site, "visual", visual);
                pool.Add(site);
            }
            float rank = (float)Call(hud, "SupplyRank", local, player, (position - player).sqrMagnitude, 0f);
            int slot = (int)Call(hud, "FindMedicalReplacement", player, rank);
            Require(slot == 7, "LOCAL_CANISTER_DENIED_BY_FULL_POOL");
            var moved = (GameObject)Read(pool[slot], "visual");
            moved.transform.position = position;
            pool[slot] = local;
            Set(local, "visual", moved);
            Set(hud, "replacementFrame", -1);
            Require((int)Call(hud, "FindMedicalReplacement", player, 0f) == 6,
                "LOCAL_CANISTER_IMMEDIATELY_EVICTED");
            Require((int)Call(hud, "FindMedicalReplacement", player + Vector3.up * 3f, 0f) == slot,
                "OLD_FLOOR_CANISTER_KEPT_PRIORITY");
            Set(local, "visual", null);
            pool.Clear();
            Set(hud, "replacementFrame", -1);
        }

        private static void VerifyRoomCanisterOrder(GameObject root)
        {
            var child = new GameObject("Local supply order");
            child.SetActive(false);
            child.transform.SetParent(root.transform);
            var hud = child.AddComponent<AarisOfflineTacticalHUD>();
            var sites = (System.Collections.IList)Read(hud, "medicalSites");
            var siteType = sites.GetType().GetGenericArguments()[0];
            var wall = Enum.Parse(siteType.GetField("kind").FieldType, "GlooCanister");
            // Include the floor above, a taken one, a retry, outdoor loot and
            // a close canister in the last batch of a dense neighbourhood.
            for (int i = 0; i < 99; i++)
            {
                var site = Activator.CreateInstance(siteType);
                Set(site, "compoundCandidate", i == 3 ? -1 : i);
                Set(site, "kind", wall);
                Set(site, "position", i == 0 ? Vector3.up * 3f :
                    Vector3.right * (i == 98 ? 2f : i < 4 ? 1f : 9f));
                Set(site, "taken", i == 1);
                Set(site, "retry", i == 2 ? 5f : 0f);
                sites.Add(site);
            }
            Set(hud, "medicalCandidateCount", -1);
            Set(hud, "medicalCandidatesCached", true);
            Call(hud, "RefreshMedicalCandidates", Vector3.zero);
            for (int i = 0; i < 3; i++)
            {
                object[] args = { Vector3.zero, 1f, sites.Count, 48, 0 };
                Call(hud, "PrioritizeRoomCanister", args);
                Require((int)args[4] == (i < 2 ? 48 : 3), "ROOM_SCAN_OVERRAN_VISITS");
            }
            for (int i = 0; i < sites.Count; i++)
                Require((int)Call(hud, "SupplyOrdinal", i) == (i == 0 ? 98 : i - 1),
                    "ROOM_PRIORITY_LOST_OR_REPEATED_ORDINAL");
            Call(hud, "RefreshMedicalCandidates", Vector3.up * 3f);
            Call(hud, "PrioritizeRoomCanister", Vector3.up * 3f, 1f, sites.Count, 99, 0);
            Require((int)Read(hud, "firstCanisterOrdinal") == 0,
                "CACHED_QUERY_RETAINED_LOWER_FLOOR_PRIORITY");
        }

        private static int VerifyRoomPoints(AarisWeaponLootWorld world, Component home,
            Terrain[] terrains, int rolls, ref int checks, ref int swaps)
        {
            var type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisLootCandidate", true);
            var c = Activator.CreateInstance(type);
            var floor = home.GetComponent<MeshCollider>();
            Set(c, "roomFloor", floor);
            Set(c, "kind", "indoor");
            Vector3[] previous = null;
            object history = NewRoomHistory();
            var planner = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisRoomLoot", true);
            string origin = home.name.Replace("__AarisPersistentCover_", "");
            for (uint seed = 1; seed <= rolls; seed++)
            {
                Vector3 pivot = home.transform.position;
                var plan = home is AarisArchitecturalTraversal route
                    ? MakeRoomPlan(route, origin, seed, history)
                    : Call(planner, "CreateLandmark", floor,
                        Call(typeof(AarisWeaponLootWorld), "TerrainAt", pivot.x, pivot.z, terrains), origin, seed, history);
                Require(plan != null, "No floor layout for " + origin);
                var support = (Collider)Read(plan, "floor");
                bool exterior = home is MeshCollider;
                Require(exterior ? support is TerrainCollider : support == floor, "WRONG_SUPPORT_" + origin);
                Set(c, "roomFloor", support);
                var rooms = (Array)Read(plan, "rooms");
                var points = new List<Vector3>();
                int address = 0;
                foreach (object room in rooms)
                {
                    Vector3 gun = (Vector3)Read(room, "gun"), wall = (Vector3)Read(room, "gloo");
                    Require((gun - wall).sqrMagnitude >= 2.499f * 2.499f, "ROOM_PAIR_SPACING " + home.name);
                    if (previous != null && ((gun - previous[2 * address + 1]).sqrMagnitude < 1.2f * 1.2f ||
                        (wall - previous[2 * address]).sqrMagnitude < 1.2f * 1.2f)) swaps++;
                    Call(history, "RememberSpots", origin, address++, gun, wall);
                    points.Add(gun);
                    points.Add(wall);
                }
                points.Add((Vector3)Read(plan, "ammo"));
                points.Add((Vector3)Read(plan, "medical"));
                points.Add((Vector3)Read(plan, "armor"));
                for (int i = 0; i < points.Count; i++)
                {
                    var p = points[i];
                    if (previous != null) Require(p != previous[i], "Repeated placement " + home.name);
                    if (previous != null && i < rooms.Length * 2)
                        Require((p - previous[i]).sqrMagnitude >= 1.2f * 1.2f,
                            "ROOM_REMATCH_TOO_CLOSE " + home.name + " seed=" + seed + " item=" + i);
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
                if (!exterior)
                {
                    Require(rooms.Length >= 2 || (bool)Read(plan, "extraWeapon"), "Single gun " + origin);
                    if ((bool)Read(plan, "hasExtra")) CheckExtra("extra", false);
                    if ((bool)Read(plan, "hasRoof"))
                    {
                        CheckExtra("roofGun", true);
                        CheckExtra("roofStock", true);
                        Require(((Vector3)Read(plan, "roofGun") - (Vector3)Read(plan, "roofStock")).sqrMagnitude >=
                            1.4f * 1.4f, "Roof supply overlaps gun " + origin);
                        checks++;
                    }

                    void CheckExtra(string field, bool rooftop)
                    {
                        Vector3 p = (Vector3)Read(plan, field);
                        foreach (var existing in points)
                            Require((p - existing).sqrMagnitude >= 1f, "Bonus overlap " + origin);
                        if (rooftop)
                        {
                            object[] landing = { default(Vector3) };
                            Require((bool)Call(home, "TryRoofLanding", landing) &&
                                (p - (Vector3)landing[0]).sqrMagnitude >= 1.5f * 1.5f, "Stair exit blocked " + origin);
                        }
                        Set(c, "rooftop", rooftop);
                        Set(c, "x", p.x); Set(c, "y", p.y); Set(c, "z", p.z);
                        object[] args = { c, terrains, default(Vector3), default(Vector3), 0f, 0f, false };
                        Require((bool)Call(world, "TryResolve", args) &&
                            ((Vector3)args[2] - p).sqrMagnitude < .01f,
                            "BONUS_FLOOR_FAIL " + origin + " seed=" + seed + " " + field + " at " + p);
                        Set(c, "rooftop", false);
                    }
                    if ((bool)Read(plan, "hasExtra")) checks++;
                    if ((bool)Read(plan, "hasRoof")) checks++;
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
