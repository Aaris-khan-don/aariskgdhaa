using System;
using UnityEditor;

namespace Aaris.MapReview.Editor
{
    // Editor assembly cannot reference runtime-internal AarisVehicleType.
    // JsonUtility reads only fields needed from the SAME shipped catalogue.
    [Serializable]
    internal sealed class AarisVehicleStudioCatalog
    {
        public AarisVehicleStudioRecord[] vehicles;
    }

    [Serializable]
    internal sealed class AarisVehicleStudioRecord
    {
        public string id, drivetrain;
        public float referenceWidthMetres, referenceLengthMetres;
        public float maxSpeedMetres, massKg, tyreGripScale;
        public float suspensionScale, steeringScale, suspensionTravelScale;
    }

    /// <summary>
    /// Compatibility entry point for the canonical production-factory fleet capture.
    /// Uses AARIS_FLEET_QA_DIR and the same four-car-and-bike evidence contract.
    /// </summary>
    public static class AarisVehiclePhotoStudio
    {
        [MenuItem("Aaris/CI/Capture genuine imported vehicle previews")]
        public static void Capture()
        {
            AarisVehicleFleetVisualQA.Capture();
        }
    }
}
