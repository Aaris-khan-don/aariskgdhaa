#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        [Serializable] private sealed class CompoundEvidence
        {
            public string origin, tier, gun, gunFloor, ammoFloor, medkitFloor;
            public Vector3 gunPosition, ammoPosition, medkitPosition;
            public float seconds;
            public int ammunitionReceived, medkitsReceived;
            public bool actualRuntimeHome;
        }

        private static AarisWeaponLootWorld compoundWorld;
        private static AarisCompoundLootPlan.Home[] compoundHomes;
        private static CompoundEvidence compoundEvidence;
        private static int compoundSample, compoundStep, compoundRoundsBefore, compoundReserveBefore, compoundMedkitsBefore;
        private static float compoundStarted, compoundStepStarted;
        private static AarisWeaponState compoundGunState;
        private static object compoundAmmo, compoundMedkit;
        private static readonly Collider[] compoundPlacementHits = new Collider[32];
        private static readonly RaycastHit[] compoundDiagnosticFloorHits = new RaycastHit[128];
        private static float nextCompoundDiagnosticAt;

        [Serializable] private sealed class CompoundStreamObservation
        {
            public string reason, utc, sourceCommit, origin, choice, dropPhase;
            public string botPickupProvenance = "A consumed slot is not attributed here. " +
                "Correlate candidate index with existing AARIS_BOT_GROUND_LOOT entries in the retained unity.log.";
            public int phase, sample, step, nativeFrame, candidateIndex, candidateCount, alternateProbeSweep,
                activeCount, droppedCount, cachedTerrainCount, nearbyCount, streamFramesRemaining,
                firstCellX, lastCellX, firstCellZ, lastCellZ;
            public float elapsedSeconds, unscaledSeconds, timeScale, nextProbeAt, nextRefreshAt,
                candidatePlanarMetres, candidate3DMetres, playerHealth;
            public bool consumed, selectedVisual, selectedVisualActive, worldEnabled, worldActive,
                inventoryEnabled, playerAlive, matchFinished, directorStarted, directorCanEngage,
                dropDefersLoot, hasLandingAuthority, playerBindingMatches, nearbyCacheValid,
                selectedIndexInNearby, selectedCellInCachedRectangle;
            public Vector3 playerPosition, candidatePosition, selectedVisualPosition;
            public string persistentSupport;
            public bool persistentSupportEnabled, persistentSupportActive;
            public Bounds persistentSupportBounds;
            public CompoundActiveObservation[] active;
            public CompoundSupportObservation currentHeightSupport, originalWarehouseHeightSupport;
            public string[] loadedScenes;
        }

        [Serializable] private sealed class CompoundSupportObservation
        {
            public string scope = "Read-only native rays/capsule at the same XZ; nearest upward surface is observational, " +
                "not a claim that gameplay selected or accepted that support.";
            public Vector3 candidatePosition, supportPoint;
            public bool floorHitsSaturated, supportFound, supportWithinAuthoredTolerance, roofFound, capsuleBlocked;
            public float supportHeightDifference, roofDistance;
            public string supportCollider, roofCollider;
            public CompoundFloorObservation[] floorHits;
        }

        [Serializable] private sealed class CompoundActiveObservation
        {
            public int index;
            public string name, gun;
            public Vector3 position;
            public float metres;
            public bool active, consumed;
        }

        [Serializable] private sealed class CompoundFloorObservation
        {
            public string collider, scene;
            public Vector3 point, normal;
            public float authoredHeightDifference;
            public bool enabled, active;
        }

        // Phase17 is outside the measured profiling window. These sparse QA
        // observations allocate/serialize deliberately; they never invoke a
        // production resolver, change retry cursors, consume loot or restock it.
        // Native support rays run only at initial approach, first primary visual
        // readiness and final timeout. Warehouse comparisons never edit a slot.
        private static void ObserveCompoundStream(AarisCompoundLootPlan.Home home,
            string reason, bool force = false, bool observePhysics = false)
        {
            if (phase != 17 || !force && Time.unscaledTime < nextCompoundDiagnosticAt) return;
            nextCompoundDiagnosticAt = Time.unscaledTime + 2f;
            var candidates = (Array)Read(compoundWorld, "candidates");
            var choices = (AarisWeaponSpec[])Read(compoundWorld, "choices");
            var consumed = (bool[])Read(compoundWorld, "consumed");
            var visuals = (AarisWeaponPickup[])Read(compoundWorld, "candidateVisuals");
            var nearby = (IList)Read(compoundWorld, "nearbyCandidateIndices");
            var active = (IList)Read(compoundWorld, "active");
            var terrains = (Terrain[])Read(compoundWorld, "cachedTerrains");
            int index = home.FirstIndex;
            object candidate = candidates.GetValue(index);
            Vector3 point = new Vector3((float)Read(candidate, "x"),
                (float)Read(candidate, "y"), (float)Read(candidate, "z"));
            Vector3 playerPosition = motor.transform.position;
            Vector3 delta = point - playerPosition;
            var visual = visuals[index];
            var matchEnd = motor.GetComponent<AarisOfflineMatchEnd>();
            object worldDrop = Read(compoundWorld, "drop");
            var item = new CompoundStreamObservation {
                reason = reason, utc = DateTime.UtcNow.ToString("O"), sourceCommit = report.sourceCommit,
                phase = phase, sample = compoundSample, step = compoundStep, nativeFrame = Time.frameCount,
                origin = home.Origin, candidateIndex = index, candidateCount = candidates.Length,
                elapsedSeconds = Time.time - compoundStarted, unscaledSeconds = Time.unscaledTime,
                timeScale = Time.timeScale, playerPosition = playerPosition, candidatePosition = point,
                candidatePlanarMetres = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z),
                candidate3DMetres = delta.magnitude, choice = choices[index] != null ? choices[index].id : "",
                consumed = consumed[index], selectedVisual = visual != null,
                selectedVisualActive = visual != null && visual.gameObject.activeInHierarchy,
                selectedVisualPosition = visual != null ? visual.transform.position : Vector3.zero,
                worldEnabled = compoundWorld.enabled, worldActive = compoundWorld.gameObject.activeInHierarchy,
                inventoryEnabled = inventory != null && inventory.isActiveAndEnabled,
                playerAlive = health != null && !health.IsDead,
                playerHealth = health != null ? health.CurrentHealth : -1f,
                matchFinished = matchEnd != null && matchEnd.IsFinished,
                directorStarted = (bool)Read(director, "started"), directorCanEngage = (bool)Read(director, "CanEngage"),
                dropPhase = worldDrop != null ? Read(worldDrop, "Phase").ToString() : "absent",
                dropDefersLoot = worldDrop != null && (bool)Read(worldDrop, "ShouldDeferGroundLoot"),
                hasLandingAuthority = (bool)Read(compoundWorld, "HasLandingAuthority"),
                playerBindingMatches = (Transform)Read(compoundWorld, "player") == motor.transform,
                nextProbeAt = ((float[])Read(compoundWorld, "nextCandidateProbeAt"))[index],
                alternateProbeSweep = ((byte[])Read(compoundWorld, "alternateProbeSweep"))[index],
                nextRefreshAt = (float)Read(compoundWorld, "nextRefresh"),
                streamFramesRemaining = (int)Read(compoundWorld, "streamFramesRemaining"),
                nearbyCacheValid = (bool)Read(compoundWorld, "nearbyCandidateCellsCached"), nearbyCount = nearby.Count,
                firstCellX = (int)Read(compoundWorld, "cachedFirstCellX"), lastCellX = (int)Read(compoundWorld, "cachedLastCellX"),
                firstCellZ = (int)Read(compoundWorld, "cachedFirstCellZ"), lastCellZ = (int)Read(compoundWorld, "cachedLastCellZ"),
                activeCount = active.Count, droppedCount = ((IList)Read(compoundWorld, "dropped")).Count,
                cachedTerrainCount = terrains != null ? terrains.Length : 0,
                active = new CompoundActiveObservation[active.Count],
                loadedScenes = new string[SceneManager.sceneCount]
            };
            for (int i = 0; i < nearby.Count; i++) if ((int)nearby[i] == index) item.selectedIndexInNearby = true;
            int cellX = Mathf.FloorToInt(point.x / 64f), cellZ = Mathf.FloorToInt(point.z / 64f);
            item.selectedCellInCachedRectangle = cellX >= item.firstCellX && cellX <= item.lastCellX &&
                cellZ >= item.firstCellZ && cellZ <= item.lastCellZ;
            for (int i = 0; i < active.Count; i++)
            {
                var pickup = (AarisWeaponPickup)active[i];
                item.active[i] = pickup == null ? new CompoundActiveObservation { name = "destroyed" } :
                    new CompoundActiveObservation { index = (int)Read(pickup, "CandidateIndex"), name = pickup.name,
                        gun = pickup.State != null && pickup.State.Spec != null ? pickup.State.Spec.id : "",
                        position = pickup.transform.position, metres = Vector3.Distance(playerPosition, pickup.transform.position),
                        active = pickup.gameObject.activeInHierarchy, consumed = (bool)Read(pickup, "IsConsumed") };
            }
            for (int i = 0; i < item.loadedScenes.Length; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                item.loadedScenes[i] = scene.path + " loaded=" + scene.isLoaded;
            }
            var cover = GameObject.Find("__AarisPersistentCover_" + home.Origin);
            var collider = cover != null ? cover.GetComponent<Collider>() : null;
            if (collider != null)
            {
                item.persistentSupport = collider.GetType().Name + ":" + collider.name;
                item.persistentSupportEnabled = collider.enabled; item.persistentSupportActive = collider.gameObject.activeInHierarchy;
                item.persistentSupportBounds = collider.bounds;
            }
            if (observePhysics)
            {
                item.currentHeightSupport = ObserveCompoundSupport(point);
                float originalY = float.NaN;
                if (index == 39 && home.Origin == "SouthernAirfield_warehouse_loading_dock_02") originalY = 24.955f;
                else if ((index == 45 && home.Origin == "FreightDistrict_warehouse_loading_dock_02") ||
                         (index == 48 && home.Origin == "FreightDistrict_warehouse_loading_dock_03")) originalY = -1.072f;
                if (!float.IsNaN(originalY)) item.originalWarehouseHeightSupport =
                    ObserveCompoundSupport(new Vector3(point.x, originalY, point.z));
            }
            File.AppendAllText(Path.Combine(folder, "compound-stream-observations.jsonl"), JsonUtility.ToJson(item) + "\n");
        }

        private static CompoundSupportObservation ObserveCompoundSupport(Vector3 candidatePosition)
        {
            var item = new CompoundSupportObservation { candidatePosition = candidatePosition };
            int count = Physics.RaycastNonAlloc(item.candidatePosition + Vector3.up * 1.9f, Vector3.down,
                compoundDiagnosticFloorHits, 3.3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            item.floorHitsSaturated = count == compoundDiagnosticFloorHits.Length;
            item.floorHits = new CompoundFloorObservation[count];
            float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = compoundDiagnosticFloorHits[i];
                float difference = Mathf.Abs(hit.point.y - item.candidatePosition.y);
                item.floorHits[i] = new CompoundFloorObservation { collider = hit.collider.GetType().Name + ":" + hit.collider.name,
                    scene = hit.collider.gameObject.scene.path, point = hit.point, normal = hit.normal,
                    authoredHeightDifference = difference, enabled = hit.collider.enabled,
                    active = hit.collider.gameObject.activeInHierarchy };
                if (hit.normal.y < .94f || difference >= closest) continue;
                closest = difference; item.supportFound = true; item.supportPoint = hit.point;
                item.supportCollider = item.floorHits[i].collider; item.supportHeightDifference = difference;
            }
            if (!item.supportFound) return item;
            // These are observations of the nearest upward surface, including
            // a surface outside the production .85m authored-height tolerance.
            // They do not claim that this surface was selected by gameplay.
            item.supportWithinAuthoredTolerance = item.supportHeightDifference < .85f;
            item.roofFound = Physics.Raycast(item.supportPoint + Vector3.up * .78f, Vector3.up,
                out RaycastHit roof, 15f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (item.roofFound) { item.roofDistance = roof.distance; item.roofCollider = roof.collider.GetType().Name + ":" + roof.collider.name; }
            Vector3 center = item.supportPoint + Vector3.up * .43f;
            item.capsuleBlocked = Physics.CheckCapsule(center + Vector3.down * .05f, center + Vector3.up * .25f,
                .19f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            return item;
        }

        private static bool Premium(string origin, int neighbors) =>
            (bool)Call(typeof(AarisCompoundLootPlan), "IsPremiumHome", origin, neighbors);

        private static void VerifyCompoundTierBoundaries()
        {
            Check(!Premium(null, 4) && !Premium("", 4) && !Premium("POI_unknown_01", 100),
                "Production tier classifier rejects absent and unknown model families");
            string[] anchors = { "detached_two_storey_house", "row_three_townhouses", "HanokVillage" };
            for (int i = 0; i < anchors.Length; i++)
            {
                string origin = "QA_" + anchors[i] + "_01";
                Check(!Premium(origin, 3) && Premium(origin, 4) && Premium(origin.ToUpperInvariant(), 4),
                    "Production premium anchor boundary at four nearby homes", anchors[i]);
            }
            Check(Premium("QA_warehouse_loading_dock_01", 1) && !Premium("QA_warehouse_loading_dock_01", 0),
                "An isolated warehouse is premium only with a valid home population");
            string[] basics = { "a_frame_cabin", "bungalow_house", "pitched_roof_cottage", "garage_apartment",
                "two_bedroom_garage_house", "lighthouse", "unknown_small_home" };
            for (int i = 0; i < basics.Length; i++)
                Require(!Premium("QA_" + basics[i] + "_01", 100), "SMALL_MODEL_PROMOTED_BY_DENSITY_" + basics[i]);
            Check(!Premium("QA_fakewarehouse_loading_dock_01", 4) &&
                !Premium("QA_detached_two_storey_houses_01", 4) &&
                !Premium("QA_notdetached_two_storey_house_01", 4) &&
                !Premium("QA_warehouse_loading_dockside_01", 4),
                "Production classifier rejects misleading model token prefixes and suffixes");
            Check(true, "Small home families remain basic even inside a dense compound");
        }

        private static object CompoundSite(int candidate, string kind)
        {
            foreach (object site in (IList)Read(tactical, "medicalSites"))
                if ((int)Read(site, "compoundCandidate") == candidate && Read(site, "kind").ToString() == kind) return site;
            return null;
        }

        private static AarisCompoundLootPlan.Home SelectCompoundHome(string preferred, string token, bool premium)
        {
            var plan = compoundWorld.CompoundPlan;
            var consumed = (bool[])Read(compoundWorld, "consumed");
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < plan.HomeCount; i++)
                {
                    var home = plan.GetHome(i);
                    if (home.IsPremium != premium || home.Origin.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0 ||
                        pass == 0 && home.Origin != preferred || consumed[home.FirstIndex]) continue;
                    object ammo = CompoundSite(home.SecondIndex, "Ammo"), medkit = CompoundSite(home.ThirdIndex, "Medkit");
                    if (ammo != null && medkit != null && !(bool)Read(ammo, "taken") && !(bool)Read(medkit, "taken")) return home;
                }
            throw new InvalidOperationException("NO_UNCONSUMED_REPRESENTATIVE_COMPOUND_" + token);
        }

        private static void BeginCompoundPickupSamples()
        {
            compoundWorld = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
            Require(compoundWorld != null && compoundWorld.CompoundPlan != null, "PHYSICAL_COMPOUND_WORLD_MISSING");
            compoundHomes = new[] {
                SelectCompoundHome("ClockTowerTown_a_frame_cabin_02", "_a_frame_cabin_", false),
                SelectCompoundHome("ClockTowerTown_detached_two_storey_house_05", "_detached_two_storey_house_", true),
                SelectCompoundHome("SouthernAirfield_warehouse_loading_dock_02", "_warehouse_loading_dock_", true),
                SelectCompoundHome("ValleySettlement_OpenDetached_Random_03", "_OpenDetached_Random_", false),
                SelectActualRuntimeHome()
            };
            compoundSample = 0;
            phase = 17;
            BeginCompoundSample();
        }

        private static void BeginCompoundSample()
        {
            var home = compoundHomes[compoundSample];
            compoundEvidence = new CompoundEvidence { origin = home.Origin, tier = home.IsPremium ? "premium" : "basic",
                actualRuntimeHome = home.IsRuntime };
            compoundAmmo = CompoundSite(home.SecondIndex, "Ammo");
            compoundMedkit = CompoundSite(home.ThirdIndex, "Medkit");
            compoundStarted = compoundStepStarted = Time.time;
            compoundStep = 0;
            // Relocation is a disclosed QA fixture. Streaming, floor resolution,
            // LOS checks, automatic medical collection and manual gun pickup
            // remain the unchanged production paths.
            object[] ground = { home.Center.x + 14f, home.Center.z, 0f, 2f };
            Require((bool)Call(director, "TryGetGround", ground), "COMPOUND_APPROACH_HAS_NO_TERRAIN_" + home.Origin);
            PlacePlayer(new Vector3(home.Center.x + 14f, (float)ground[2] + .2f, home.Center.z));
            // Delay only automatic medical collection while the gun is tested,
            // so nearby valid supplies are not accidentally consumed first.
            Set(tactical, "nextMedicalPickup", Time.time + 60f);
            Set(tactical, "medkits", (int)Read(tactical, "MedkitCapacity"));
            Set(tactical, "shownMedkits", -1);
            ObserveCompoundStream(home, "initial_approach", true, true);
        }

        private static int CarriedReserve()
        {
            var stowed = (AarisEquippedGun)Read(inventory, "stowed");
            return (inventory.Current != null ? inventory.Current.Reserve : 0) + (stowed != null ? stowed.Reserve : 0);
        }

        private static void PlaceNearCompoundItem(Vector3 spot, out string support)
        {
            support = "";
            for (int i = 0; i < 12; i++)
            {
                float angle = i * Mathf.PI / 6f;
                Vector3 probe = spot + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 1.25f;
                if (!Physics.Raycast(probe + Vector3.up * .8f, Vector3.down, out RaycastHit floor,
                    2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) || floor.normal.y < .7f ||
                    floor.collider.transform.IsChildOf(motor.transform)) continue;
                Vector3 feet = floor.point + Vector3.up * .06f;
                float radius = capsule.radius - .025f;
                Vector3 low = feet + Vector3.up * (radius + .04f);
                Vector3 high = feet + Vector3.up * (capsule.height - radius);
                int count = Physics.OverlapCapsuleNonAlloc(low, high, radius, compoundPlacementHits,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (count == compoundPlacementHits.Length) continue;
                bool blocked = false;
                for (int n = 0; n < count; n++)
                    if (compoundPlacementHits[n] != null && !compoundPlacementHits[n].transform.IsChildOf(motor.transform))
                    { blocked = true; break; }
                if (blocked) continue;
                PlacePlayer(feet);
                support = floor.collider.GetType().Name + ":" + floor.collider.name;
                return;
            }
            throw new InvalidOperationException("NO_NATIVE_WALKABLE_CLEAR_PICKUP_APPROACH_" + compoundEvidence.origin + "_" + spot);
        }

        private static void CompoundPickupSamples()
        {
            var home = compoundHomes[compoundSample];
            if (Time.time - compoundStarted >= 45f) ObserveCompoundStream(home, "timeout", true, true);
            Require(Time.time - compoundStarted < 45f, "PHYSICAL_COMPOUND_PICKUP_TIMEOUT_" + home.Origin + "_step" + compoundStep);
            if (compoundStep == 0)
            {
                var pickup = ((AarisWeaponPickup[])Read(compoundWorld, "candidateVisuals"))[home.FirstIndex];
                if (pickup == null) { ObserveCompoundStream(home, "awaiting_primary_visual"); return; }
                ObserveCompoundStream(home, "primary_visual_ready", true, true);
                compoundGunState = pickup.State;
                compoundEvidence.gun = compoundGunState.Spec.id;
                compoundEvidence.gunPosition = pickup.transform.position;
                PlaceNearCompoundItem(pickup.transform.position, out compoundEvidence.gunFloor);
                Require((bool)Call(compoundWorld, "CanReachPickup", pickup), "STREAMED_COMPOUND_GUN_BLOCKED_BY_NATIVE_OR_CACHED_WALL");
                compoundWorld.RequestPickup();
                compoundStep = 1; compoundStepStarted = Time.time;
            }
            else if (compoundStep == 1)
            {
                Require(Time.time - compoundStepStarted < 5f, "REAL_COMPOUND_GUN_REQUEST_NOT_ACCEPTED_" + home.Origin);
                if (!((bool[])Read(compoundWorld, "consumed"))[home.FirstIndex]) return;
                var carried = inventory.Current != null ? inventory.Current.CaptureState() : null;
                Check(carried != null && carried.Spec.id == compoundGunState.Spec.id && carried.SpreadSeed == compoundGunState.SpreadSeed,
                    "Actual streamed compound gun reaches inventory through the ordinary pickup request", home.Origin);
                Set(inventory.Current, "reserve", 0);
                var stowed = (AarisEquippedGun)Read(inventory, "stowed");
                if (stowed != null) Set(stowed, "reserve", 0);
                compoundStep = 2; compoundStepStarted = Time.time;
            }
            else if (compoundStep == 2)
            {
                var visual = (GameObject)Read(compoundAmmo, "visual");
                if (visual == null) return;
                compoundEvidence.ammoPosition = visual.transform.position;
                compoundRoundsBefore = (int)Read(compoundAmmo, "rounds");
                compoundReserveBefore = CarriedReserve();
                PlaceNearCompoundItem(visual.transform.position, out compoundEvidence.ammoFloor);
                Require((bool)Call(tactical, "CanCollectMedical", compoundAmmo, true), "COMPOUND_AMMO_BLOCKED_BY_NATIVE_OR_CACHED_WALL");
                Set(tactical, "nextMedicalPickup", 0f);
                compoundStep = 3; compoundStepStarted = Time.time;
            }
            else if (compoundStep == 3)
            {
                Require(Time.time - compoundStepStarted < 5f, "REAL_COMPOUND_AMMO_NOT_COLLECTED_" + home.Origin);
                int received = compoundRoundsBefore - (int)Read(compoundAmmo, "rounds");
                if (received <= 0) return;
                Check(CarriedReserve() - compoundReserveBefore >= received,
                    "Actual streamed compound ammunition transfers through normal automatic collection", home.Origin);
                compoundEvidence.ammunitionReceived = received;
                Set(tactical, "nextMedicalPickup", Time.time + 60f);
                Set(tactical, "medkits", 0);
                Set(tactical, "shownMedkits", -1);
                compoundMedkitsBefore = 0;
                compoundStep = 4; compoundStepStarted = Time.time;
            }
            else if (compoundStep == 4)
            {
                Require(!(bool)Read(compoundMedkit, "taken"), "COMPOUND_MEDKIT_CONSUMED_BEFORE_OBSERVATION");
                var visual = (GameObject)Read(compoundMedkit, "visual");
                if (visual == null) return;
                compoundEvidence.medkitPosition = visual.transform.position;
                PlaceNearCompoundItem(visual.transform.position, out compoundEvidence.medkitFloor);
                Require((bool)Call(tactical, "CanCollectMedical", compoundMedkit, true), "COMPOUND_MEDKIT_BLOCKED_BY_NATIVE_OR_CACHED_WALL");
                Set(tactical, "nextMedicalPickup", 0f);
                compoundStep = 5; compoundStepStarted = Time.time;
            }
            else
            {
                Require(Time.time - compoundStepStarted < 5f, "REAL_COMPOUND_MEDKIT_NOT_COLLECTED_" + home.Origin);
                if (!(bool)Read(compoundMedkit, "taken")) return;
                compoundEvidence.medkitsReceived = (int)Read(tactical, "medkits") - compoundMedkitsBefore;
                Check(compoundEvidence.medkitsReceived > 0,
                    "Actual streamed compound medkit transfers through normal automatic collection", home.Origin);
                VerifyConsumedRuntimeDuplicate(home);
                compoundEvidence.seconds = Time.time - compoundStarted;
                report.physicalCompoundSamples.Add(compoundEvidence);
                if (++compoundSample < compoundHomes.Length) { BeginCompoundSample(); return; }
                Check(report.physicalCompoundSamples.Count == 5,
                    "Five representative physical locations completed gun, ammunition and healing pickups",
                    "basic cabin, premium anchor, warehouse, newly covered OpenDetached, actual successful expansion; not every home physically surveyed");
                PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
                BeginBufferedActionCancellation();
            }
        }
    }
}
#endif
