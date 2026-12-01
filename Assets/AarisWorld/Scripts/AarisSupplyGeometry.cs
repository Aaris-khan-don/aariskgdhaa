using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    internal enum AarisSupplyKind
    {
        Medkit, Helmet, Backpack, VestKit, GlooCanister, FragPickup
    }

    internal static class AarisSupplyGeometry
    {
        private static Mesh medical, helmet, crate, backpack, vest, canister, grenade;
        private static Material finish;

        internal static Material Finish
        {
            get
            {
                if (finish == null) finish = Resources.Load<Material>("AarisGroundSupplies");
                return finish;
            }
        }

        private static Mesh Shared(ref Mesh mesh, string resource)
        {
            if (mesh == null)
            {
                mesh = Resources.Load<Mesh>(resource);
                if (mesh != null && mesh.isReadable) mesh.UploadMeshData(true);
            }
            return mesh;
        }

        internal static Mesh Crate => Shared(ref crate, "AarisLootAmmoCrate");

        private static Mesh MeshFor(AarisSupplyKind kind)
        {
            switch (kind)
            {
                case AarisSupplyKind.Medkit: return Shared(ref medical, "AarisLootMedical");
                case AarisSupplyKind.Helmet: return Shared(ref helmet, "AarisLootHelmet");
                case AarisSupplyKind.Backpack: return Shared(ref backpack, "AarisLootBackpack");
                case AarisSupplyKind.VestKit: return Shared(ref vest, "AarisLootVestKit");
                case AarisSupplyKind.GlooCanister: return Shared(ref canister, "AarisLootGlooCanister");
                case AarisSupplyKind.FragPickup: return Shared(ref grenade, "AarisLootFragPickup");
                default: return null;
            }
        }

        internal static GameObject Create(AarisSupplyKind kind)
        {
            Mesh mesh = MeshFor(kind);
            Material material = Finish;
            if (mesh == null || material == null) return null;

            var root = new GameObject("Aaris Supply " + kind);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return root;
        }
    }
}
