using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    // Applied before the first world frame on Adreno 610. The world camera's
    // existing render target and the native-resolution overlay HUD keep their
    // authored configuration.
    internal readonly struct AarisAdreno610RenderSettings
    {
        private const float MaximumRenderScale = .80f;
        private const float MaximumShadowDistance = 80f;
        private const int MaximumShadowmapResolution = 1024;

        private readonly UniversalRenderPipelineAsset pipeline;
        private readonly Light mainLight;
        private readonly LightShadows originalLightShadows;
        private readonly float originalRenderScale, appliedRenderScale, originalShadowDistance;
        private readonly int originalMsaa, originalCascades, originalShadowmapResolution;
        private readonly bool originalHdr;

        internal bool Applied => pipeline != null;

        internal AarisAdreno610RenderSettings(UniversalRenderPipelineAsset pipeline)
            : this(pipeline, false) { }

        internal AarisAdreno610RenderSettings(UniversalRenderPipelineAsset pipeline, bool lowLoad)
        {
            this.pipeline = pipeline;
            mainLight = FindMainLight();
            originalLightShadows = mainLight != null ? mainLight.shadows : LightShadows.None;
            originalRenderScale = pipeline.renderScale;
            originalMsaa = pipeline.msaaSampleCount;
            originalShadowDistance = pipeline.shadowDistance;
            originalCascades = pipeline.shadowCascadeCount;
            originalShadowmapResolution = pipeline.mainLightShadowmapResolution;
            originalHdr = pipeline.supportsHDR;

            float ceiling = lowLoad
                ? AarisMobileWorldBudget.LowLoadScale(Mathf.Min(Screen.width, Screen.height))
                : MaximumRenderScale;
            pipeline.renderScale = appliedRenderScale = Mathf.Min(originalRenderScale, ceiling);
            pipeline.msaaSampleCount = 1;
            pipeline.shadowDistance = Mathf.Min(originalShadowDistance, MaximumShadowDistance);
            pipeline.shadowCascadeCount = 1;
            pipeline.mainLightShadowmapResolution = Mathf.Min(originalShadowmapResolution, MaximumShadowmapResolution);
            pipeline.supportsHDR = false;
            if (originalLightShadows == LightShadows.Soft)
                mainLight.shadows = LightShadows.Hard;
        }

        internal void Restore()
        {
            if (pipeline == null) return;
            // A pipeline asset can survive match reloads. Keep any later
            // settings written by another controller.
            if (Mathf.Approximately(pipeline.renderScale, appliedRenderScale))
                pipeline.renderScale = originalRenderScale;
            if (pipeline.msaaSampleCount == 1) pipeline.msaaSampleCount = originalMsaa;
            if (Mathf.Approximately(pipeline.shadowDistance, Mathf.Min(originalShadowDistance, MaximumShadowDistance)))
                pipeline.shadowDistance = originalShadowDistance;
            if (pipeline.shadowCascadeCount == 1) pipeline.shadowCascadeCount = originalCascades;
            if (pipeline.mainLightShadowmapResolution == Mathf.Min(originalShadowmapResolution, MaximumShadowmapResolution))
                pipeline.mainLightShadowmapResolution = originalShadowmapResolution;
            if (!pipeline.supportsHDR) pipeline.supportsHDR = originalHdr;
            if (mainLight != null && originalLightShadows == LightShadows.Soft &&
                mainLight.shadows == LightShadows.Hard)
                mainLight.shadows = originalLightShadows;
        }

        private static Light FindMainLight()
        {
            Light sun = RenderSettings.sun;
            if (sun != null && sun.isActiveAndEnabled && sun.type == LightType.Directional)
                return sun;

            // URP falls back to the brightest visible directional light
            // when the scene doesn't assign RenderSettings.sun.
            Light brightest = null;
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.isActiveAndEnabled && light.type == LightType.Directional &&
                    (brightest == null || light.intensity > brightest.intensity))
                    brightest = light;
            return brightest;
        }
    }
}
