#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        [Serializable] private sealed class AuthoredResidentialManifest
        {
            public int residentialRoots;
            public AuthoredResidentialHome[] houses;
        }
        [Serializable] private sealed class AuthoredResidentialHome { public string name; }
        [Serializable] private sealed class CompoundGenerationEvidence
        {
            public int match, sceneGeneration, expansionInstance, lootWorldInstance, placed, receipts, registered, pending;
        }
        private static AarisSettlementExpansion compoundExpansion;
        private static object retiredReceiptLedger;
        private static int retiredReceiptGeneration, retiredExpansionInstance, retiredLootWorldInstance;

        private static void ObserveFreshCompoundGeneration()
        {
            compoundExpansion = Object.FindFirstObjectByType<AarisSettlementExpansion>();
            compoundWorld = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
            Require(compoundExpansion != null && compoundWorld != null, "NEW_SCENE_COMPOUND_OWNERS_MISSING");
            VerifyRoomRematch(compoundWorld);
            int generation = motor.gameObject.scene.handle;
            Check(compoundExpansion.RuntimeLootGeneration == generation && compoundWorld.RuntimeCompoundGeneration == generation,
                "Scene-owned compound receipts use the current native scene generation", "match=" + report.matchesObserved);
            if (report.completedRestarts > 0)
            {
                Check(generation != retiredReceiptGeneration &&
                    compoundExpansion.GetInstanceID() != retiredExpansionInstance &&
                    compoundWorld.GetInstanceID() != retiredLootWorldInstance,
                    "Restart creates new expansion, loot world and receipt generation");
                Require(retiredReceiptLedger != null, "RETIRED_RECEIPT_LEDGER_NOT_CAPTURED");
                object[] readOld = { 0, default(AarisCompoundLootReceipt) };
                Check((int)Read(retiredReceiptLedger, "Count") == 0 &&
                    (int)Read(retiredReceiptLedger, "AppliedCount") == 0 &&
                    (int)Read(retiredReceiptLedger, "PendingCount") == 0 &&
                    !(bool)Call(retiredReceiptLedger, "TryGet", readOld),
                    "Destroyed match closes and clears every previous compound receipt");
                retiredReceiptLedger = null;
            }
            for (int i = 0; i < compoundExpansion.RuntimeLootReceiptCount; i++)
            {
                Require(compoundExpansion.TryGetRuntimeLootReceipt(i, out var receipt) && receipt.Generation == generation,
                    "STALE_RECEIPT_VISIBLE_IN_NEW_MATCH");
            }
            report.compoundGenerations.Add(new CompoundGenerationEvidence {
                match = report.matchesObserved, sceneGeneration = generation,
                expansionInstance = compoundExpansion.GetInstanceID(), lootWorldInstance = compoundWorld.GetInstanceID(),
                placed = compoundExpansion.Placed, receipts = compoundExpansion.RuntimeLootReceiptCount,
                registered = compoundExpansion.RuntimeLootRegisteredCount, pending = compoundExpansion.RuntimeLootPendingCount
            });
        }

        private static void RetainCompoundGenerationForRestart()
        {
            Require(compoundExpansion != null && compoundWorld != null, "RESTART_COMPOUND_OWNERS_MISSING");
            // Rebuild next match's expected expansion positions from what
            // actually registered this match, independently of the live ledger.
            var plan = compoundWorld.CompoundPlan;
            for (int i = plan.AuthoredHomeCount; i < plan.HomeCount; i++)
            {
                string origin = plan.GetHome(i).Origin;
                var layout = Call(compoundWorld, "RoomsFor", origin);
                int address = 0;
                foreach (object room in (Array)Read(layout, "rooms"))
                    Call(expansionReplay, "RememberSpots", origin, address++, Read(room, "gun"), Read(room, "gloo"));
            }
            retiredReceiptLedger = Read(compoundExpansion, "runtimeLootReceipts");
            retiredReceiptGeneration = compoundExpansion.RuntimeLootGeneration;
            retiredExpansionInstance = compoundExpansion.GetInstanceID();
            retiredLootWorldInstance = compoundWorld.GetInstanceID();
            retiredObjects[8] = compoundExpansion;
            retiredObjects[9] = compoundWorld;
        }

        private static void VerifyEveryAuthoredResidentialHome(AarisCompoundLootPlan plan)
        {
            string manifestPath = Path.Combine(Application.dataPath,
                "AarisWorld/Generated/BattleRoyaleHomes/AuthoringManifest.json");
            var authored = JsonUtility.FromJson<AuthoredResidentialManifest>(File.ReadAllText(manifestPath));
            Require(authored != null && authored.houses != null && authored.residentialRoots == 83 && authored.houses.Length == 83,
                "CURRENT_RESIDENTIAL_AUTHORING_MANIFEST_INVALID");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var home in authored.houses)
            {
                Require(home != null && !string.IsNullOrEmpty(home.name) && unique.Add(home.name),
                    "AUTHORING_MANIFEST_HAS_DUPLICATE_HOME");
                Require(plan.TryFindHome(home.name, out int index) && !plan.GetHome(index).IsRuntime,
                    "CURRENT_AUTHORED_RESIDENCE_HAS_NO_STATIC_SURVIVAL_PACK_" + home.name);
            }
            report.authoredResidentialRoots = unique.Count;
            report.staticCompoundPacks = plan.AuthoredHomeCount;
            Check(plan.AuthoredHomeCount == 88 && unique.Count == 83,
                "All 83 current authored residences plus five existing landmarks have static survival packs");
        }

        private static void VerifyRuntimeCompoundReceipts(AarisWeaponLootWorld world)
        {
            Require(compoundExpansion != null && world != null && world.CompoundPlan != null, "RUNTIME_COMPOUND_OWNERS_MISSING");
            int receipts = compoundExpansion.RuntimeLootReceiptCount;
            Check(receipts > 0 && receipts <= 18 && receipts <= compoundExpansion.Placed &&
                world.RuntimeCompoundCapacity == 18 && world.RuntimeCompoundCount == receipts &&
                compoundExpansion.RuntimeLootRegisteredCount == receipts && compoundExpansion.RuntimeLootPendingCount == 0 &&
                world.RuntimeCompoundPendingCount == 0 && tactical.RuntimeMedicalCompoundCount == receipts &&
                world.CompoundPlan.HomeCount == 88 + receipts,
                "Only actual successful expansion homes publish bounded weapon and medical packs",
                "placed=" + compoundExpansion.Placed + "; residential receipts=" + receipts);
            var choices = (AarisWeaponSpec[])Read(world, "choices");
            var candidates = (Array)Read(world, "candidates");
            for (int i = 0; i < receipts; i++)
            {
                Require(compoundExpansion.TryGetRuntimeLootReceipt(i, out var receipt) &&
                    receipt.Generation == compoundExpansion.RuntimeLootGeneration, "PLACED_HOME_RECEIPT_GENERATION_INVALID");
                Require(world.CompoundPlan.TryFindHome(receipt.Origin, out int index), "PLACED_HOME_RECEIPT_NOT_REGISTERED");
                var home = world.CompoundPlan.GetHome(index);
                Transform placed = compoundExpansion.transform.Find(receipt.Origin);
                Require(placed != null, "RECEIPT_HAS_NO_ACTUAL_PLACED_HOME_" + receipt.Origin);
                Require(placed.TryGetComponent<AarisArchitecturalTraversal>(out var traversal),
                    "RECEIPT_HAS_NO_ACTUAL_TRAVERSAL_" + receipt.Origin);
                Require(traversal.TryGetGroundEntryLootPoints(out Vector3 primary, out Vector3 ammo, out Vector3 medical),
                    "RECEIPT_HAS_NO_ACTUAL_PLACED_OPEN_ENTRY_" + receipt.Origin);
                Require(home.IsRuntime && !home.IsPremium && choices[home.FirstIndex] != null &&
                    choices[home.FirstIndex].category != "Pistol" &&
                    (primary - receipt.Primary).sqrMagnitude < .0001f &&
                    (ammo - receipt.Ammo).sqrMagnitude < .0001f &&
                    (medical - receipt.Medical).sqrMagnitude < .0001f,
                    "RUNTIME_PACK_DID_NOT_USE_FINAL_PLACED_ENTRY_TRANSFORM_" + receipt.Origin);
                int[] slots = { home.FirstIndex, home.SecondIndex, home.ThirdIndex };
                // The receipt is still the immutable doorway anchor. Recompute
                // the expected room coordinates independently of registration.
                object layout = MakeRoomPlan(traversal, receipt.Origin, (uint)Read(world, "matchSeed"), expansionReplay);
                var rooms = (Array)Read(layout, "rooms");
                Vector3[] positions = { (Vector3)Read(rooms.GetValue(0), "gun"),
                    (Vector3)Read(layout, "ammo"), (Vector3)Read(layout, "medical") };
                for (int n = 0; n < slots.Length; n++)
                {
                    object candidate = candidates.GetValue(slots[n]);
                    Require(candidate != null && (MeshCollider)Read(candidate, "roomFloor") == placed.GetComponent<MeshCollider>() &&
                        (string)Read(candidate, "origin") == receipt.Origin &&
                        (string)Read(candidate, "kind") == "indoor" &&
                        (new Vector3((float)Read(candidate, "x"), (float)Read(candidate, "y"),
                            (float)Read(candidate, "z")) - positions[n]).sqrMagnitude < .0001f,
                        "REGISTERED_RUNTIME_CANDIDATE_LOST_FINAL_WORLD_POSE");
                }
            }
            Check(!compoundExpansion.TryGetRuntimeLootReceipt(-1, out _) &&
                !compoundExpansion.TryGetRuntimeLootReceipt(receipts, out _),
                "Fixed receipt ledger rejects out-of-range reads");
            var unrelated = new GameObject("QA unplaced home receipt rejection");
            try
            {
                Check(!compoundExpansion.RegisterPlacedHomeLoot(unrelated) &&
                    compoundExpansion.RuntimeLootReceiptCount == receipts && world.RuntimeCompoundCount == receipts,
                    "An unplaced object cannot mint an expansion loot receipt");
            }
            finally { Object.Destroy(unrelated); }
            report.runtimeCompoundPacks = receipts;
            VerifyRegisteredRooms(world, tactical);
        }

        private static AarisCompoundLootPlan.Home SelectActualRuntimeHome()
        {
            var plan = compoundWorld.CompoundPlan;
            var consumed = (bool[])Read(compoundWorld, "consumed");
            for (int i = 0; i < plan.HomeCount; i++)
            {
                var home = plan.GetHome(i);
                if (!home.IsRuntime || consumed[home.FirstIndex]) continue;
                object ammo = CompoundSite(home.SecondIndex, "Ammo"), medkit = CompoundSite(home.ThirdIndex, "Medkit");
                if (ammo != null && medkit != null && !(bool)Read(ammo, "taken") && !(bool)Read(medkit, "taken")) return home;
            }
            throw new InvalidOperationException("NO_UNCONSUMED_ACTUAL_EXPANSION_HOME");
        }

        private static void VerifyConsumedRuntimeDuplicate(AarisCompoundLootPlan.Home home)
        {
            if (!home.IsRuntime) return;
            var plan = compoundWorld.CompoundPlan;
            Transform actual = compoundExpansion.transform.Find(home.Origin);
            Require(actual != null, "CONSUMED_EXPANSION_INSTANCE_MISSING");
            int count = plan.HomeCount, receipts = compoundExpansion.RuntimeLootReceiptCount;
            int medicalCount = ((IList)Read(tactical, "medicalSites")).Count;
            bool ammoTaken = (bool)Read(compoundAmmo, "taken"), medkitTaken = (bool)Read(compoundMedkit, "taken");
            int ammoRemaining = (int)Read(compoundAmmo, "rounds");
            Check(!compoundExpansion.RegisterPlacedHomeLoot(actual.gameObject),
                "Repeated successful-placement callback rejects an already consumed runtime home", home.Origin);
            int receiptIndex = -1;
            for (int i = 0; i < receipts; i++)
                if (compoundExpansion.TryGetRuntimeLootReceipt(i, out var receipt) && receipt.Origin == home.Origin)
                { receiptIndex = i; break; }
            Require(receiptIndex >= 0 && (bool)Call(compoundWorld, "TryRegisterRuntimeCompound", compoundExpansion, receiptIndex),
                "EXISTING_RUNTIME_RECEIPT_RETRY_NOT_ACKNOWLEDGED");
            Check(plan.HomeCount == count && compoundExpansion.RuntimeLootReceiptCount == receipts &&
                ((IList)Read(tactical, "medicalSites")).Count == medicalCount &&
                ((bool[])Read(compoundWorld, "consumed"))[home.FirstIndex] &&
                (bool)Read(compoundAmmo, "taken") == ammoTaken && (int)Read(compoundAmmo, "rounds") == ammoRemaining &&
                (bool)Read(compoundMedkit, "taken") == medkitTaken,
                "Receipt retry never restocks consumed gun, ammunition or medkit slots", home.Origin);
        }
    }
}
#endif
