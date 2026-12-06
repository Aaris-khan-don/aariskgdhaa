#if UNITY_EDITOR
using System;
using System.Collections;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static readonly object[] heldMedicalSites = new object[8];
        private static object closerMedicalSite;
        private static Vector3 medicalPoolStart, medicalPoolDestination;
        private static int medicalPoolStep, medicalPoolFrames;
        private static float medicalPoolStarted, medicalPoolApproachStarted, medicalPoolPreviousPickup;
        private static bool medicalPoolPickupHeld;

        private static void BeginMedicalPoolAdmission()
        {
            compoundWorld = UnityEngine.Object.FindFirstObjectByType<AarisWeaponLootWorld>();
            Require(compoundWorld != null && compoundWorld.CompoundPlan != null, "POOL_NATIVE_COMPOUND_WORLD_MISSING");
            // A real dense authored neighborhood, not a fabricated list of pickups.
            object[] ground = { -394.030854f, -174.21f, 0f, 2f };
            Require((bool)Call(director, "TryGetGround", ground), "POOL_APPROACH_GROUND_MISSING");
            medicalPoolStart = new Vector3(-394.030854f, (float)ground[2] + .15f, -174.21f);
            PlacePlayer(medicalPoolStart);
            medicalPoolPreviousPickup = (float)Read(tactical, "nextMedicalPickup");
            Set(tactical, "nextMedicalPickup", Time.unscaledTime + 60f);
            medicalPoolPickupHeld = true;
            medicalPoolStep = medicalPoolFrames = 0;
            medicalPoolStarted = Time.time;
            phase = 21;
        }

        private static bool NativeClearPoolApproach(Vector3 probe, out Vector3 feet)
        {
            feet = default;
            if (!Physics.Raycast(probe + Vector3.up, Vector3.down, out RaycastHit floor, 2f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) || floor.normal.y < .7f ||
                floor.collider.transform.IsChildOf(motor.transform)) return false;
            feet = floor.point + Vector3.up * .06f;
            float radius = capsule.radius - .025f;
            int count = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * (radius + .04f),
                feet + Vector3.up * (capsule.height - radius), radius, compoundPlacementHits,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == compoundPlacementHits.Length) return false;
            for (int i = 0; i < count; i++)
                if (compoundPlacementHits[i] != null && !compoundPlacementHits[i].transform.IsChildOf(motor.transform)) return false;
            return true;
        }

        private static bool ChooseCloserRealMedicalSite(IList active)
        {
            var sites = (IList)Read(tactical, "medicalSites");
            var plan = compoundWorld.CompoundPlan;
            int preferred = -1;
            if (plan.TryFindHome("ValleySettlement_OpenDetached_Random_03", out int preferredHome))
                preferred = plan.GetHome(preferredHome).ThirdIndex;
            for (int pass = 0; pass < 2; pass++)
                foreach (object site in sites)
                {
                    int candidate = (int)Read(site, "compoundCandidate");
                    if (candidate < 0 || pass == 0 && candidate != preferred ||
                        (bool)Read(site, "taken") || (GameObject)Read(site, "visual") != null ||
                        Time.unscaledTime < (float)Read(site, "retry")) continue;
                    string kind = Read(site, "kind").ToString();
                    if (kind != "Ammo" && kind != "Medkit") continue;
                    Vector3 logical = (Vector3)Read(site, "position");
                    Vector3 flatDelta = logical - motor.transform.position; flatDelta.y = 0f;
                    if (flatDelta.sqrMagnitude > 17f * 17f) continue;
                    object[] resolve = { candidate, (Vector2)Read(site, "compoundOffset"), Vector3.zero, Vector3.zero };
                    if (!(bool)Call(compoundWorld, "TryResolveCompoundSupply", resolve)) continue;
                    Vector3 actual = (Vector3)resolve[2];
                    for (int direction = 0; direction < 8; direction++)
                    {
                        float angle = direction * Mathf.PI / 4f;
                        Vector3 proposal = actual + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 3.2f;
                        Vector3 travel = proposal - motor.transform.position; travel.y = 0f;
                        if (travel.sqrMagnitude > 14f * 14f || !NativeClearPoolApproach(proposal, out Vector3 feet)) continue;
                        bool retained = true; float farthest = 0f;
                        for (int i = 0; i < active.Count; i++)
                        {
                            var visual = (GameObject)Read(active[i], "visual");
                            if (visual == null || (bool)Read(active[i], "taken")) { retained = false; break; }
                            Vector3 delta = visual.transform.position - feet; delta.y = 0f;
                            float distance = delta.magnitude;
                            if (distance >= 55f) { retained = false; break; }
                            farthest = Mathf.Max(farthest, distance);
                        }
                        Vector3 gap = actual - feet; gap.y = 0f;
                        if (!retained || gap.magnitude + 1.1f >= farthest) continue;
                        closerMedicalSite = site; medicalPoolDestination = feet;
                        report.fullPoolTargetCandidate = candidate;
                        report.fullPoolOldFarthestMetres = farthest;
                        report.fullPoolTargetMetres = gap.magnitude;
                        return true;
                    }
                }
            return false;
        }

        private static void MedicalPoolAdmission()
        {
            var active = (IList)Read(tactical, "activeMedicalSites");
            Require(active.Count <= 8, "MEDICAL_VISUAL_POOL_EXCEEDED_EIGHT");
            Require(Time.time - medicalPoolStarted < 18f, "NATIVE_FULL_MEDICAL_POOL_FIXTURE_TIMEOUT_count=" + active.Count);
            if (medicalPoolStep == 0)
            {
                if (active.Count != 8 || !ChooseCloserRealMedicalSite(active)) return;
                for (int i = 0; i < 8; i++) heldMedicalSites[i] = active[i];
                Check(true, "Eight actual authored medical visuals fill the native pool before a closer approach");
                PlacePlayer(medicalPoolDestination);
                medicalPoolApproachStarted = Time.time; medicalPoolFrames = 0; medicalPoolStep = 1;
                return;
            }
            medicalPoolFrames++;
            for (int i = 0; i < heldMedicalSites.Length; i++)
                Require(!(bool)Read(heldMedicalSites[i], "taken"), "MEDICAL_POOL_EVICTION_CONSUMED_AN_UNCOLLECTED_ITEM");
            var admitted = (GameObject)Read(closerMedicalSite, "visual");
            if (admitted == null || !active.Contains(closerMedicalSite))
            {
                Require(Time.time - medicalPoolApproachStarted < 5f, "FULL_POOL_STARVED_CLOSER_VALID_MEDICAL_SUPPLY");
                return;
            }
            bool evicted = false;
            for (int i = 0; i < heldMedicalSites.Length; i++) if (!active.Contains(heldMedicalSites[i])) evicted = true;
            Check(evicted && medicalPoolFrames >= 1 && active.Count <= 8 && !(bool)Read(closerMedicalSite, "taken"),
                "Ordinary medical streaming replaces retained farther content with a nearer real item without consuming it",
                "candidate=" + report.fullPoolTargetCandidate + "; native frames=" + medicalPoolFrames);
            report.fullPoolAdmissionSeconds = Time.time - medicalPoolApproachStarted;
            report.fullPoolStart = medicalPoolStart; report.fullPoolApproach = medicalPoolDestination;
            CleanupMedicalPoolAdmission();
            BeginCompoundPickupSamples();
        }

        private static void CleanupMedicalPoolAdmission()
        {
            if (medicalPoolPickupHeld && tactical != null) Set(tactical, "nextMedicalPickup", medicalPoolPreviousPickup);
            medicalPoolPickupHeld = false;
            closerMedicalSite = null;
            Array.Clear(heldMedicalSites, 0, heldMedicalSites.Length);
        }
    }
}
#endif
