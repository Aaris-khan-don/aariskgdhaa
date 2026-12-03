using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    /// <summary>
    /// Preserves the authored last-LOD silhouette while its full-detail
    /// scene is not resident. The original collider stays in the persistent
    /// world on a separately indexed, mesh-identical physics proxy.
    /// No per-frame polling, reflection, allocation or quality downgrade.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisChunkFallbackVisibility : MonoBehaviour
    {
        [SerializeField] private string chunkScenePath;
        [SerializeField] private string stagedVisualName = "";
        [SerializeField] private Renderer[] silhouetteRenderers = new Renderer[0];
        private static readonly Dictionary<string, ChunkVisuals> chunks =
            new Dictionary<string, ChunkVisuals>(StringComparer.Ordinal);
        private static readonly Dictionary<int, ChunkVisuals> loadedScenes =
            new Dictionary<int, ChunkVisuals>();
        private static readonly Dictionary<int, HashSet<string>> stagedScenes =
            new Dictionary<int, HashSet<string>>();
        private ChunkVisuals registeredChunk;

        private sealed class ChunkVisuals
        {
            internal readonly string Path;
            internal readonly List<AarisChunkFallbackVisibility> Members =
                new List<AarisChunkFallbackVisibility>();
            internal readonly List<int> LoadedHandles = new List<int>(1);

            internal ChunkVisuals(string path) { Path = path; }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry()
        {
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            chunks.Clear();
            loadedScenes.Clear();
            stagedScenes.Clear();
        }

        private void OnEnable()
        {
            if (string.IsNullOrEmpty(chunkScenePath))
            {
                ShowSilhouette(true);
                return;
            }
            if (chunks.Count == 0)
            {
                SceneManager.sceneLoaded += HandleSceneLoaded;
                SceneManager.sceneUnloaded += HandleSceneUnloaded;
            }
            if (!chunks.TryGetValue(chunkScenePath, out registeredChunk))
            {
                registeredChunk = new ChunkVisuals(chunkScenePath);
                chunks.Add(chunkScenePath, registeredChunk);
                // A manager can be enabled after one or more instances of its
                // detail scene. Seed only on the first registration per path.
                int sceneCount = SceneManager.sceneCount;
                for (int i = 0; i < sceneCount; i++)
                {
                    Scene scene = SceneManager.GetSceneAt(i);
                    if (scene.isLoaded && scene.path == chunkScenePath)
                        TrackLoadedScene(registeredChunk, scene.handle);
                }
            }
            registeredChunk.Members.Add(this);
            RefreshSilhouette(registeredChunk);
        }

        private void OnDisable()
        {
            if (registeredChunk != null)
            {
                registeredChunk.Members.Remove(this);
                if (registeredChunk.Members.Count == 0)
                {
                    foreach (int handle in registeredChunk.LoadedHandles)
                        loadedScenes.Remove(handle);
                    chunks.Remove(registeredChunk.Path);
                    if (chunks.Count == 0)
                    {
                        SceneManager.sceneLoaded -= HandleSceneLoaded;
                        SceneManager.sceneUnloaded -= HandleSceneUnloaded;
                    }
                }
                registeredChunk = null;
            }
            // A disabled manager releases its part of the distant skyline.
            ShowSilhouette(true);
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            string path = scene.path;
            if (!string.IsNullOrEmpty(path) &&
                chunks.TryGetValue(path, out ChunkVisuals chunk))
                TrackLoadedScene(chunk, scene.handle);
        }

        private static void HandleSceneUnloaded(Scene scene)
        {
            // Unity can invalidate the path before it sends sceneUnloaded.
            // The event handle still identifies the exact loaded instance.
            int handle = scene.handle;
            if (!loadedScenes.TryGetValue(handle, out ChunkVisuals chunk)) return;
            loadedScenes.Remove(handle);
            chunk.LoadedHandles.Remove(handle);
            foreach (AarisChunkFallbackVisibility member in chunk.Members)
                member.RefreshSilhouette(chunk);
        }

        private static void TrackLoadedScene(ChunkVisuals chunk, int handle)
        {
            if (loadedScenes.ContainsKey(handle)) return;
            loadedScenes.Add(handle, chunk);
            chunk.LoadedHandles.Add(handle);
            foreach (AarisChunkFallbackVisibility member in chunk.Members)
                member.RefreshSilhouette(chunk);
        }

        internal static void RegisterStagedScene(int handle, HashSet<string> readyVisuals)
        {
            stagedScenes.Add(handle, readyVisuals);
        }

        internal static void SetStagedVisual(int handle, string name, bool ready)
        {
            if (!stagedScenes.TryGetValue(handle, out HashSet<string> visuals)) return;
            if (ready ? !visuals.Add(name) : !visuals.Remove(name)) return;
            if (!loadedScenes.TryGetValue(handle, out ChunkVisuals chunk)) return;
            foreach (AarisChunkFallbackVisibility member in chunk.Members)
                if (string.Equals(member.stagedVisualName, name, StringComparison.Ordinal))
                    member.RefreshSilhouette(chunk);
        }

        internal static void UnregisterStagedScene(int handle)
        {
            // sceneUnloaded can follow the stage object's destruction. Keep
            // that instance from being mistaken for an integrated legacy scene.
            if (loadedScenes.TryGetValue(handle, out ChunkVisuals chunk))
            {
                loadedScenes.Remove(handle);
                chunk.LoadedHandles.Remove(handle);
                foreach (AarisChunkFallbackVisibility member in chunk.Members)
                    member.RefreshSilhouette(chunk);
            }
            stagedScenes.Remove(handle);
        }

        private void RefreshSilhouette(ChunkVisuals chunk)
        {
            foreach (int handle in chunk.LoadedHandles)
                if (!stagedScenes.TryGetValue(handle, out HashSet<string> ready) ||
                    (!string.IsNullOrEmpty(stagedVisualName) && ready.Contains(stagedVisualName)))
                {
                    ShowSilhouette(false);
                    return;
                }
            ShowSilhouette(true);
        }

#if UNITY_6000_0_OR_NEWER
        private AarisChunkHlodGroup hlod;
        internal bool WantsSilhouette { get; private set; } = true;

        internal void BindHlod(AarisChunkHlodGroup group) { hlod = group; }

        internal void UnbindHlod(AarisChunkHlodGroup group)
        {
            if (hlod != group) return;
            hlod = null;
            SetSilhouetteRenderers(WantsSilhouette);
        }
#endif

        private void ShowSilhouette(bool visible)
        {
#if UNITY_6000_0_OR_NEWER
            if (hlod != null && WantsSilhouette == visible) return;
            WantsSilhouette = visible;
            if (hlod != null)
            {
                hlod.Refresh(this);
                return;
            }
#endif
            SetSilhouetteRenderers(visible);
        }

        internal void SetSilhouetteRenderers(bool visible)
        {
            if (silhouetteRenderers == null) return;
            for (int i = 0; i < silhouetteRenderers.Length; i++)
            {
                Renderer renderer = silhouetteRenderers[i];
                if (renderer != null && renderer.enabled != visible)
                    renderer.enabled = visible;
            }
        }
    }
}
