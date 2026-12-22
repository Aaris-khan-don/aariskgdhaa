using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineTacticalHUD
    {
        // Keep per-drop state off every field, room and preallocated runtime
        // site. A discarded supply still occupies just one object.
        private sealed class OwnerSupply : MedicalSite
        {
            public float recoveredDurability;
            public AarisWeaponSpec ammoSource;
            public AarisOwnerDropLock ownerLock;
            public Quaternion dropRotation;
        }

        private const int MaximumOwnerDrops = 32;
        private readonly List<OwnerSupply> ownerDrops = new List<OwnerSupply>(MaximumOwnerDrops);
        private MedicalSite manualSupply;
        internal int BackpackLevel => backpackLevel;

        private bool CanUseBag => initialized && HasTacticalAuthority &&
            AarisTacticalAwareness.IsBagOpen(transform) && (drop == null || drop.HasLanded) &&
            (vehicle == null || !vehicle.IsDriving);

        internal bool CanDropBackpack => backpackLevel > 0 && medkits <= maxMedkits;

        private static bool InSupplyReach(Vector3 delta)
        {
            const float radius = AarisOwnerDropLock.PickupRadius;
            return Mathf.Abs(delta.y) < 1.25f && delta.x * delta.x + delta.z * delta.z <= radius * radius;
        }

        internal bool DropBagAmmo(AarisEquippedGun gun)
        {
            if (!CanUseBag || gun == null || gun.Spec == null || gun.Reserve <= 0 ||
                inventory == null || (gun != inventory.Current && gun != inventory.Stowed)) return false;
            int rounds = Mathf.Min(gun.Reserve, gun.Spec.magazineSize);
            var site = new OwnerSupply { kind = AarisSupplyKind.Ammo, rounds = rounds, ammoSource = gun.Spec };
            if (!PlaceOwnerDrop(site)) return false;
            gun.RemoveReserve(rounds);
            return true;
        }

        internal bool DropBagSupply(AarisSupplyKind kind)
        {
            if (!CanUseBag) return false;
            var site = new OwnerSupply { kind = kind };
            bool helmet = kind == AarisSupplyKind.Helmet;
            switch (kind)
            {
                case AarisSupplyKind.Medkit:
                    if (medkits <= 0) return false;
                    break;
                case AarisSupplyKind.FragPickup:
                    if (fragGrenades <= 0) return false;
                    break;
                case AarisSupplyKind.GlooCanister:
                    if (gloo == null || gloo.Count <= 0) return false;
                    break;
                case AarisSupplyKind.Backpack:
                    if (!CanDropBackpack) return false;
                    site.level = backpackLevel;
                    break;
                case AarisSupplyKind.Helmet:
                case AarisSupplyKind.VestKit:
                    if (medicalHealth == null ||
                        !medicalHealth.GetArmor(helmet, out site.premiumArmor, out site.recoveredDurability))
                        return false;
                    break;
                default: return false;
            }

            // A player keeps the inventory item if the ground or pool rejects it.
            if (!PlaceOwnerDrop(site)) return false;
            switch (kind)
            {
                case AarisSupplyKind.Medkit: medkits--; break;
                case AarisSupplyKind.FragPickup: fragGrenades--; break;
                case AarisSupplyKind.GlooCanister: gloo.RemoveWall(); break;
                case AarisSupplyKind.Backpack: backpackLevel = 0; break;
                default: medicalHealth.RemoveArmor(helmet); break;
            }
            return true;
        }

        private bool PlaceOwnerDrop(OwnerSupply site)
        {
            if (ownerDrops.Count >= MaximumOwnerDrops || compoundLootWorld == null ||
                !compoundLootWorld.TryFindDropSpot(out site.position, out site.dropRotation, requireReachable: true))
                return false;

            site.ownerLock = new AarisOwnerDropLock(Time.unscaledTime);
            if (!TrySpawnMedicalCase(site, out _, immediateDrop: true)) return false;
            ownerDrops.Add(site);
            activeMedicalSites.Add(site);
            return true;
        }

        private void RefreshDroppedSupplies(Vector3 playerPosition, float now)
        {
            for (int i = 0; i < ownerDrops.Count; i++)
            {
                OwnerSupply site = ownerDrops[i];
                Vector3 delta = site.position - playerPosition;
                float distanceSquared = delta.x * delta.x + delta.z * delta.z;
                site.ownerLock.AllowsAutoPickup(distanceSquared, now);
                if (site.visual != null || now < site.retry ||
                    distanceSquared > MedicalActivationMetres * MedicalActivationMetres) continue;
                if (TrySpawnMedicalCase(site, out bool deferred)) activeMedicalSites.Add(site);
                else if (!deferred) site.retry = now + 1f;
                // Restore at most one dropped visual per refresh.
                break;
            }
        }
    }
}
