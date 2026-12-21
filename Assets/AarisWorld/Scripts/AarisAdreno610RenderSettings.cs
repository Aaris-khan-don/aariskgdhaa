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

        // Copies of this value must consume the same restoration once.
        // Created only when the profile is installed, never per frame.
        private sealed class RestoreTargets
        {
            internal UniversalRenderPipelineAsset pipeline;
            internal Light softLight;
        }

        private readonly RestoreTargets targets;
        private readonly float originalRenderScale, originalShadowDistance;
        private readonly int originalMsaa, originalCascades, originalShadowmapResolution;
        private readonly bool originalHdr;

        internal bool Applied => targets != null && (targets.pipeline != null ||
            (targets.softLight != null && targets.softLight.shadows == LightShadows.Hard));

        internal AarisAdreno610RenderSettings(UniversalRenderPipelineAsset pipeline)
        {
            if (pipeline == null) { this = default; return; }
            Light mainLight = FindMainLight();
            targets = new RestoreTargets { pipeline = pipeline };
            originalRenderScale = pipeline.renderScale;
            originalMsaa = pipeline.msaaSampleCount;
            originalShadowDistance = pipeline.shadowDistance;
            originalCascades = pipeline.shadowCascadeCount;
            originalShadowmapResolution = pipeline.mainLightShadowmapResolution;
            originalHdr = pipeline.supportsHDR;

            pipeline.renderScale = Mathf.Min(originalRenderScale, MaximumRenderScale);
            pipeline.msaaSampleCount = 1;
            pipeline.shadowDistance = Mathf.Min(originalShadowDistance, MaximumShadowDistance);
            pipeline.shadowCascadeCount = 1;
            pipeline.mainLightShadowmapResolution = Mathf.Min(originalShadowmapResolution, MaximumShadowmapResolution);
            pipeline.supportsHDR = false;
            if (mainLight != null && mainLight.shadows == LightShadows.Soft)
            {
                targets.softLight = mainLight;
                mainLight.shadows = LightShadows.Hard;
            }
        }

        internal void Restore()
        {
            if (targets == null) return;
            var pipeline = targets.pipeline;
            Light mainLight = targets.softLight;
            targets.pipeline = null;
            targets.softLight = null;
            // The scene light can outlive the pipeline asset.
            if (mainLight != null && mainLight.shadows == LightShadows.Hard)
                mainLight.shadows = LightShadows.Soft;
            if (pipeline == null) return;
            // URP exposes values, not writer identities. Only restore exact
            // caps, leaving even small later adjustments in place.
            if (pipeline.renderScale == Mathf.Min(originalRenderScale, MaximumRenderScale))
                pipeline.renderScale = originalRenderScale;
            if (pipeline.msaaSampleCount == 1) pipeline.msaaSampleCount = originalMsaa;
            if (pipeline.shadowDistance == Mathf.Min(originalShadowDistance, MaximumShadowDistance))
                pipeline.shadowDistance = originalShadowDistance;
            if (pipeline.shadowCascadeCount == 1) pipeline.shadowCascadeCount = originalCascades;
            if (pipeline.mainLightShadowmapResolution == Mathf.Min(originalShadowmapResolution, MaximumShadowmapResolution))
                pipeline.mainLightShadowmapResolution = originalShadowmapResolution;
            if (!pipeline.supportsHDR) pipeline.supportsHDR = originalHdr;
        }

        private static bool CanCastRealtimeShadows(Light light)
        {
            if (light == null || !light.isActiveAndEnabled || light.type != LightType.Directional)
                return false;
            LightBakingOutput output = light.bakingOutput;
            return !output.isBaked || output.lightmapBakeType != LightmapBakeType.Baked;
        }

        private static Light FindMainLight()
        {
            Light sun = RenderSettings.sun;
            if (CanCastRealtimeShadows(sun)) return sun;

            // Before camera culling, use the brightest eligible directional
            // light. Stable ordering breaks equal-intensity ties in this scene.
            Light brightest = null;
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsSortMode.InstanceID))
                if (CanCastRealtimeShadows(light) &&
                    (brightest == null || light.intensity > brightest.intensity))
                    brightest = light;
            return brightest;
        }
    }
}
