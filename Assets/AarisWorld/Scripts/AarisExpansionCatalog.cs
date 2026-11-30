using System;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Keeps original LOD/collider prefabs as direct serialized asset references.
    /// This Resources asset bundles the local prefabs even though their source
    /// paths are in Assets/AarisWorld/Models (not under Resources).
    /// </summary>
    public sealed class AarisExpansionCatalog : ScriptableObject
    {
        [Serializable] public sealed class ArchitectureSite
        {
            public string siteName;
            public GameObject prefab;
            // Sample x/z are site-local metres; y is terrain height relative to
            // site centre. A relocated instance must preserve this baked profile.
            public Vector3[] groundProfile;
        }

        [Serializable] public sealed class RoadReservationSource
        {
            public string roadName;
            public Mesh mesh;
        }

        public RoadReservationSource[] roadReservationSources = Array.Empty<RoadReservationSource>();

        internal Mesh ResolveRoadReservationMesh(string roadName)
        {
            if (roadReservationSources == null) return null;
            foreach (var source in roadReservationSources)
                if (source != null && string.Equals(source.roadName, roadName, StringComparison.Ordinal))
                    return source.mesh;
            return null;
        }

        // Baked per-site footprints. The small array is resolved only once during
        // paced settlement startup; meshes and materials are shared asset references.
        public ArchitectureSite[] architectureSites = Array.Empty<ArchitectureSite>();

        public GameObject ResolveArchitecture(string siteName)
        {
            ArchitectureSite site = ResolveArchitectureSite(siteName);
            return site != null ? site.prefab : null;
        }

        public ArchitectureSite ResolveArchitectureSite(string siteName)
        {
            if (architectureSites == null) return null;
            for (int i = 0; i < architectureSites.Length; i++)
            {
                ArchitectureSite site = architectureSites[i];
                if (site != null && site.siteName == siteName) return site;
            }
            return null;
        }

        public GameObject cottage;
        public GameObject bungalow;
        public GameObject detached;
        public GameObject watchtower;
        // Baked, offline CC0 house prefabs with real open entrance/window apertures.
        // Explicit serialized References (no Resources.Load per house).
        public GameObject openCottage;
        public GameObject openBungalow;
        public GameObject openDetached;

        public GameObject ResolveOpen(string id)
        {
            switch (id)
            {
                case "cottage": return openCottage;
                case "bungalow": return openBungalow;
                case "detached": return openDetached;
                default: return null;
            }
        }

        public GameObject Resolve(string id)
        {
            switch (id)
            {
                case "cottage": return cottage;
                case "bungalow": return bungalow;
                case "detached": return detached;
                case "watchtower": return watchtower;
                default: return null;
            }
        }
    }

}
