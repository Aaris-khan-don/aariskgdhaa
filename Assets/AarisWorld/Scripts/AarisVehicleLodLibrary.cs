using System;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>Editor-baked mesh alternatives. Source meshes and material slots remain authoritative.</summary>
    public sealed class AarisVehicleLodLibrary : ScriptableObject
    {
        public const int CurrentVersion = 2;

        public static string ResourcePathFor(string typeId)
        {
            switch (typeId)
            {
                case "Hatchback": return "AarisVehicles/Lods/Hatchback";
                case "SUV": return "AarisVehicles/Lods/SUV";
                case "GT": return "AarisVehicles/Lods/GT";
                case "Utility": return "AarisVehicles/Lods/Utility";
                default: return null;
            }
        }

        [Serializable]
        public sealed class Entry
        {
            public Mesh sourceMesh, lod1, lod2;
            public string sourceAssetPath, sourceDependencyHash;
            public int sourceTriangles, lod1Triangles, lod2Triangles;
            public string lod1Decision, lod2Decision;
        }

        public int version = CurrentVersion;
        public string vehicleTypeId, sourceVehicleAssetPath, sourceVehicleDependencyHash;
        public Entry[] entries = Array.Empty<Entry>();
    }
}
