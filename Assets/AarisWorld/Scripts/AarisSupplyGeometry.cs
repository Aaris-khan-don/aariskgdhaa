using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    internal enum AarisSupplyKind
    {
        Medkit, Helmet, Backpack, VestKit, GlooCanister, FragPickup, Ammo
    }

    internal static class AarisSupplyGeometry
    {
        private static Mesh medical, helmet, crate, backpack, vest, canister, grenade;
        private static Material finish;

        internal static Material Finish
        {
            get
            {
                if (finish == null)
                {
                    finish = Resources.Load<Material>("AarisGroundSupplies");
                    if (finish != null) pending.Remove("AarisGroundSupplies");
                }
                return finish;
            }
        }

        // Cold world pickups retry on their normal spatial poll. Different
        // sites of the same kind share the in-flight request.
        private static readonly Dictionary<string, ResourceRequest> pending =
            new Dictionary<string, ResourceRequest>(8);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRequests() => pending.Clear();

        private static T Poll<T>(string resource) where T : UnityEngine.Object
        {
            if (!pending.TryGetValue(resource, out ResourceRequest request))
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<T>(resource,
                    AarisMobileStreamingFrameGate.Work.GroundSupply, due: true);
                if (request != null) pending.Add(resource, request);
                return null;
            }
            if (!request.isDone) return null;
            T asset = request.asset as T;
            // A missing packaged resource stays resolved for this session.
            if (asset != null) pending.Remove(resource);
            return asset;
        }

        private static bool PrepareFinish()
        {
            if (finish == null) finish = Poll<Material>("AarisGroundSupplies");
            return finish != null;
        }

        internal static bool Prepare(AarisSupplyKind kind) =>
            PrepareFinish() && MeshFor(kind, true) != null;

        internal static bool PrepareCrate() =>
            PrepareFinish() && Shared(ref crate, "AarisLootAmmoCrate", true) != null;

        private static Mesh Shared(ref Mesh mesh, string resource, bool streaming = false)
        {
            if (mesh == null)
            {
                mesh = streaming ? Poll<Mesh>(resource) : Resources.Load<Mesh>(resource);
                if (!streaming && mesh != null) pending.Remove(resource);
            }
            // Upload on the admitted construction frame, once per mesh.
            if (!streaming && mesh != null && mesh.isReadable) mesh.UploadMeshData(true);
            return mesh;
        }

        internal static Mesh Crate => Shared(ref crate, "AarisLootAmmoCrate");

        private static Mesh MeshFor(AarisSupplyKind kind, bool streaming = false)
        {
            switch (kind)
            {
                case AarisSupplyKind.Ammo: return Shared(ref crate, "AarisLootAmmoCrate", streaming);
                case AarisSupplyKind.Medkit: return Shared(ref medical, "AarisLootMedical", streaming);
                case AarisSupplyKind.Helmet: return Shared(ref helmet, "AarisLootHelmet", streaming);
                case AarisSupplyKind.Backpack: return Shared(ref backpack, "AarisLootBackpack", streaming);
                case AarisSupplyKind.VestKit: return Shared(ref vest, "AarisLootVestKit", streaming);
                case AarisSupplyKind.GlooCanister: return Shared(ref canister, "AarisLootGlooCanister", streaming);
                case AarisSupplyKind.FragPickup: return Shared(ref grenade, "AarisLootFragPickup", streaming);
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
