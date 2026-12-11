using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview
{
    /// <summary>
    /// Shared lookup for the small set of runtime-resolved shaders used by
    /// streamed world systems. A failed lookup is deliberately NOT cached:
    /// optional shaders loaded later by Unity/Resources can still become valid.
    /// </summary>
    internal static class AarisShaderCache
    {
        private static readonly Dictionary<string, Shader> shaders =
            new Dictionary<string, Shader>(16, StringComparer.Ordinal);

        internal static int CachedCount => shaders.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            shaders.Clear();
        }

        internal static Shader Find(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName)) return null;
            if (shaders.TryGetValue(shaderName, out Shader cached) && cached != null)
                return cached;

            Shader resolved = Shader.Find(shaderName);
            if (resolved != null)
                shaders[shaderName] = resolved;
            return resolved;
        }
    }

    /// <summary>
    /// Android-only shader residency scheduling for budget tile-based GPUs.
    /// Keep a bounded shader cache and submit selected shared combat
    /// mesh/material pairs to the driver before ground combat begins.
    /// </summary>
    internal sealed class AarisMobileShaderResidency : MonoBehaviour
    {
        private static readonly string[] CommonRuntimeShaders =
        {
            "Universal Render Pipeline/Lit",
            "Aaris/Mobile Subject Lit",
            "Aaris/Mobile Automotive Lit",
            "Universal Render Pipeline/Simple Lit",
            "Universal Render Pipeline/Terrain/Lit",
            "Universal Render Pipeline/Unlit",
            "Universal Render Pipeline/Particles/Unlit",
            "Aaris/Nature/FallingLeaves",
            "Sprites/Default"
        };

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool booted;
#endif
#if UNITY_ANDROID || UNITY_EDITOR
        // The shipped URP renderer excludes layers 30/31 from both opaque
        // and transparent draws. Ignore Raycast is included in both masks;
        // the isolated stage and five-metre camera range keep it offscreen.
        private const int WarmupLayer = 2;
        private Camera warmupCamera;
        private bool drawTargetsUnavailable;
        private MeshRenderer warmupRenderer;
        private MeshFilter warmupFilter;
        private RenderTexture warmupTarget;
        private UniversalRenderPipeline.SingleCameraRequest warmupRequest;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            booted = false;
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        private static void ConfigureEarlyShaderResidency()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // The project's serialized default is unlimited (0). Unity keeps
            // decompressed variant chunks until memory pressure says otherwise.
            // Cap residency before the first scene loads on the same exact
            // budget-GPU classifier already used by streaming/terrain quality.
            if (!AarisMobileRuntime.UseConstrainedGpuStreamingBudget())
                return;

            int ramMB = SystemInfo.systemMemorySize;
            // This policy specifically targets the reported 4-6 GB class.
            // Do not constrain higher-memory devices without measured evidence.
            if (ramMB > 6144) return;
            int desiredChunkCount = ramMB > 0 && ramMB <= 4096 ? 4 : 6;
            int current = Shader.maximumChunksOverride;

            // Preserve an explicitly tighter setting. Otherwise replace
            // unlimited/default inheritance with the bounded mobile residency.
            if (current <= 0 || current > desiredChunkCount)
                Shader.maximumChunksOverride = desiredChunkCount;
#endif
        }

        internal static void StartForMatch()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (booted || !AarisMobileRuntime.UseConstrainedGpuStreamingBudget())
                return;
            booted = true;
            var go = new GameObject("Aaris Mobile Shader Residency");
            DontDestroyOnLoad(go);
            go.AddComponent<AarisMobileShaderResidency>();
#endif
        }

        private IEnumerator Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            yield return null;
            yield return null;

            AarisOfflineDrop drop = FindFirstObjectByType<AarisOfflineDrop>();
            if (drop != null)
            {
                try
                {
                    float deadline = Time.unscaledTime + 0.75f;
                    for (int i = 0; i < 3; i++)
                    {
                        while (drop != null && !drop.HasLanded && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.ShaderDraw,
                            Time.unscaledTime >= deadline))
                            yield return null;
                        if (drop == null || drop.HasLanded) break;

                        long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                        Mesh mesh = i == 0 ? AarisEquippedGun.SharedMuzzleFlameMesh() :
                            AarisEquippedGun.SharedCasingMesh();
                        Material material = i == 0 ? AarisEquippedGun.SharedGunfireGlowMaterial() :
                            AarisEquippedGun.SharedCasingWarmupMaterial(i == 2);
                        DrawOffscreen(mesh, material);
                        AarisMobileStreamingFrameGate.RecordMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.ShaderDraw, startedAt);
                        yield return null;
                    }
                    // The optional leaf atlas/index load independently. Give
                    // them a short loading-screen opportunity without blocking
                    // gameplay or allocating another leaf pool. This warms the
                    // submitted state, not every possible driver pipeline.
                    float leafDeadline = Time.unscaledTime + 1.5f;
                    Mesh leafMesh;
                    Material leafMaterial;
                    while (drop != null && !drop.HasLanded && Time.unscaledTime < leafDeadline &&
                        !AarisFallingLeaves.TryGetWarmup(out leafMesh, out leafMaterial))
                        yield return null;
                    if (drop != null && !drop.HasLanded && AarisFallingLeaves.TryGetWarmup(out leafMesh, out leafMaterial))
                    {
                        while (drop != null && !drop.HasLanded && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                            AarisMobileStreamingFrameGate.Work.ShaderDraw,
                            Time.unscaledTime >= leafDeadline))
                            yield return null;
                        if (drop != null && !drop.HasLanded)
                        {
                            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
                            DrawOffscreen(leafMesh, leafMaterial);
                            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                                AarisMobileStreamingFrameGate.Work.ShaderDraw, startedAt);
                        }
                    }
                }
                finally { ReleaseDrawTargets(); }
            }

            // Existing bounded shader lookups handle the rest of the common
            // materials. End the batch at landing so it never races first use
            // during a ground fight or allocates after the match begins.
            for (int i = 0; i < CommonRuntimeShaders.Length; i++)
            {
                while ((drop == null || !drop.HasLanded) &&
                    !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                    yield return null;
                if (drop != null && drop.HasLanded) yield break;
                AarisShaderCache.Find(CommonRuntimeShaders[i]);
                yield return null;
            }
#else
            yield break;
#endif
        }

#if UNITY_ANDROID || UNITY_EDITOR
        // Editor QA calls this exact renderer; automatic scheduling and the
        // memory policy above remain Android-player-only.
        private void DrawOffscreen(Mesh mesh, Material material)
        {
            if (mesh == null || material == null || !material.shader.isSupported ||
                material.passCount == 0 || mesh.subMeshCount == 0)
                return;

            if (drawTargetsUnavailable) return;
            if (warmupCamera == null && !CreateDrawTargets())
            {
                drawTargetsUnavailable = true;
                return;
            }

            Bounds bounds = mesh.bounds;
            float scale = 0.75f / Mathf.Max(0.01f, bounds.extents.magnitude);
            Transform display = warmupRenderer.transform;
            display.localScale = Vector3.one * scale;
            display.localPosition = Vector3.forward * 2f - bounds.center * scale;
            warmupFilter.sharedMesh = mesh;
            warmupRenderer.sharedMaterial = material;
            warmupRenderer.enabled = true;
            try { RenderPipeline.SubmitRenderRequest(warmupCamera, warmupRequest); }
            finally { warmupRenderer.enabled = false; }
        }

        private bool CreateDrawTargets()
        {
            var cameraObject = new GameObject("Aaris Combat Warmup Camera");
            cameraObject.transform.SetParent(transform, false);
            // Outside the authored world and every gameplay camera's clip range.
            cameraObject.transform.position = new Vector3(0f, -10000f, 0f);
            warmupCamera = cameraObject.AddComponent<Camera>();
            warmupCamera.enabled = false;
            warmupCamera.clearFlags = CameraClearFlags.SolidColor;
            warmupCamera.backgroundColor = Color.clear;
            warmupCamera.nearClipPlane = 0.1f;
            warmupCamera.farClipPlane = 5f;
            warmupCamera.fieldOfView = 50f;
            warmupCamera.cullingMask = 1 << WarmupLayer;
            warmupCamera.useOcclusionCulling = false;
            warmupCamera.allowHDR = false;
            var cameraData = warmupCamera.GetUniversalAdditionalCameraData();
            cameraData.renderPostProcessing = false;
            cameraData.renderShadows = false;
            cameraData.requiresDepthOption = CameraOverrideOption.Off;
            cameraData.requiresColorOption = CameraOverrideOption.Off;

            var display = new GameObject("Aaris Combat Warmup Mesh");
            display.layer = WarmupLayer;
            display.transform.SetParent(cameraObject.transform, false);
            warmupFilter = display.AddComponent<MeshFilter>();
            warmupRenderer = display.AddComponent<MeshRenderer>();
            warmupRenderer.enabled = false;
            warmupRenderer.shadowCastingMode = ShadowCastingMode.Off;
            warmupRenderer.receiveShadows = false;

            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            warmupTarget = new RenderTexture(48, 48, 24, RenderTextureFormat.Default)
            {
                name = "Aaris Combat Shader Warmup",
                antiAliasing = pipeline != null ? pipeline.msaaSampleCount : 1
            };
            warmupCamera.targetTexture = warmupTarget;
            warmupRequest = new UniversalRenderPipeline.SingleCameraRequest { destination = warmupTarget };
            if (warmupTarget.Create() && RenderPipeline.SupportsRenderRequest(warmupCamera, warmupRequest))
                return true;
            ReleaseDrawTargets();
            return false;
        }

        private void ReleaseDrawTargets()
        {
            if (warmupCamera != null)
            {
                warmupCamera.targetTexture = null;
                Destroy(warmupCamera.gameObject);
                warmupCamera = null;
            }
            warmupRequest = null;
            if (warmupTarget == null) return;
            warmupTarget.Release();
            Destroy(warmupTarget);
            warmupTarget = null;
        }

        private void OnDestroy() { ReleaseDrawTargets(); }
#endif
    }
}
