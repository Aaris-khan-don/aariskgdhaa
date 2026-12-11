using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    internal static class AarisConstrainedRendering
    {
        internal const float RenderScaleCeiling = 0.80f;
        internal const float RenderScaleFloor = 0.72f;
        private const float ShadowDistance = 80f;
        private const int ShadowResolution = 1024;

        // Keep the two camera copies used by the saved refractive water shader.
        // Their targets still benefit from the smaller render resolution and LDR.
        internal static void ApplyGraphics(UniversalRenderPipelineAsset pipeline, bool adreno610)
        {
            if (!adreno610) return;

            pipeline.renderScale = Mathf.Min(pipeline.renderScale, RenderScaleCeiling);
            pipeline.msaaSampleCount = 1;
            pipeline.supportsHDR = false;
            pipeline.shadowCascadeCount = 1;
            pipeline.shadowDistance = Mathf.Min(pipeline.shadowDistance, ShadowDistance);
            pipeline.mainLightShadowmapResolution = Mathf.Min(
                pipeline.mainLightShadowmapResolution, ShadowResolution);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static UniversalRenderPipelineAsset activeProfile;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => activeProfile = null;

        internal static void InstallAdreno610Profile()
        {
            if (activeProfile != null) return;
            var selected = (QualitySettings.renderPipeline ??
                GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
            if (selected == null) return;

            // One runtime asset for the lifetime of the app. Replaying a match
            // should not switch render targets and shader states back to 4x MSAA.
            var profile = Object.Instantiate(selected);
            profile.name = selected.name + " (Adreno 610)";
            profile.hideFlags = HideFlags.DontSave;
            ApplyGraphics(profile, true);
            QualitySettings.renderPipeline = profile;
            activeProfile = profile;
        }

        internal static bool UsesAdreno610Profile(UniversalRenderPipelineAsset pipeline) =>
            activeProfile != null && ReferenceEquals(activeProfile, pipeline);

        internal static void ConfigureMainLight(UniversalRenderPipelineAsset pipeline)
        {
            if (!UsesAdreno610Profile(pipeline)) return;
            Light sun = RenderSettings.sun;
            if (sun != null && sun.shadows == LightShadows.Soft)
                sun.shadows = LightShadows.Hard;
        }
#endif
    }
}
