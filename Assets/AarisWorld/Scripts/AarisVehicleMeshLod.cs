using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Mesh-only distance selection for one existing car hierarchy. The caller samples at
    /// its existing bounded cadence. No renderers, materials, meshes or physics are created here.
    /// </summary>
    public sealed class AarisVehicleMeshLod
    {
        // A library references one car type only. Requesting a hatchback must not
        // import the source/LOD geometry for the SUV, pickup and GT as dependencies.
        sealed class TypeState
        {
            internal string id, path;
            internal ResourceRequest request;
            internal AarisVehicleLodLibrary library;
            internal Dictionary<Mesh, AarisVehicleLodLibrary.Entry> lookup;
            internal bool requested, resolved;
        }
        static readonly Dictionary<string, TypeState> states =
            new Dictionary<string, TypeState>(4, System.StringComparer.Ordinal);

        readonly MeshFilter[] filters;
        readonly Renderer[] renderers;
        readonly Mesh[] originals;
        readonly AarisVehicleLodLibrary.Entry[] entries;
        readonly TypeState state;
        readonly GameObject brakeCalipers;
        readonly int constructionFrame;
        bool bound;
        int targetLevel;

        public int TargetLevel => targetLevel;
        public int BoundMeshCount { get; private set; }
        public bool PreloadResolved => state != null && state.resolved;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSharedState()
        {
            states.Clear();
        }

        static TypeState StateFor(string vehicleTypeId)
        {
            string path = AarisVehicleLodLibrary.ResourcePathFor(vehicleTypeId);
            if (path == null) return null;
            if (!states.TryGetValue(vehicleTypeId, out var value))
            {
                value = new TypeState { id = vehicleTypeId, path = path };
                states.Add(vehicleTypeId, value);
            }
            return value;
        }

        /// <summary>Optional per-type request after that authored model is actually needed.</summary>
        public static void Preload(string vehicleTypeId) => Preload(StateFor(vehicleTypeId));

        static void Preload(TypeState value)
        {
            if (value == null || value.requested) return;
            ResourceRequest candidate = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AarisVehicleLodLibrary>(
                value.path);
            if (candidate == null) return; // The shared mobile import gate deferred this request.
            value.requested = true; value.request = candidate;
        }

        static void Resolve(TypeState value)
        {
            if (value == null || value.resolved) return;
            Preload(value);
            if (value.request == null || !value.request.isDone) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) return;
#endif
            Install(value, value.request.asset as AarisVehicleLodLibrary);
            value.request = null;
        }

        static void Install(TypeState state, AarisVehicleLodLibrary value)
        {
            state.resolved = true; state.library = value; state.lookup = null;
            if (value == null || value.vehicleTypeId != state.id || value.version != AarisVehicleLodLibrary.CurrentVersion || value.entries == null) return;
            state.lookup = new Dictionary<Mesh, AarisVehicleLodLibrary.Entry>(value.entries.Length);
            foreach (var entry in value.entries)
            {
                if (entry == null || entry.sourceMesh == null || entry.lod1 == null || entry.lod2 == null ||
                    entry.sourceMesh.subMeshCount != entry.lod1.subMeshCount ||
                    entry.sourceMesh.subMeshCount != entry.lod2.subMeshCount ||
                    entry.lod1Triangles > entry.sourceTriangles || entry.lod2Triangles > entry.lod1Triangles ||
                    state.lookup.ContainsKey(entry.sourceMesh)) continue;
                state.lookup.Add(entry.sourceMesh, entry);
            }
        }

        public AarisVehicleMeshLod(GameObject root, string vehicleTypeId)
        {
            state = StateFor(vehicleTypeId);
            brakeCalipers = root == null ? null : root.GetComponent<AarisVehicleMotor>()?.BrakeCaliperRoot;
            filters = root == null ? new MeshFilter[0] : root.GetComponentsInChildren<MeshFilter>(true);
            renderers = new Renderer[filters.Length]; originals = new Mesh[filters.Length];
            entries = new AarisVehicleLodLibrary.Entry[filters.Length];
            for (int i = 0; i < filters.Length; i++)
            {
                originals[i] = filters[i].sharedMesh;
                renderers[i] = filters[i].GetComponent<MeshRenderer>();
            }
            // The body, wheels and contacts still need the asset manager on this frame.
            // Start optional LOD IO on a subsequent distance sample.
            constructionFrame = Application.isPlaying ? Time.frameCount : -1;
        }

        void Bind()
        {
            if (bound || state == null || (!state.resolved && Time.frameCount == constructionFrame)) return;
            Resolve(state);
            if (!state.resolved) return;
            bound = true;
            if (state.lookup == null) return;
            for (int i = 0; i < originals.Length; i++)
            {
                if (originals[i] == null || !state.lookup.TryGetValue(originals[i], out var entry))
                    continue;
                // Compact in place. Unmapped wheels, cabin trim and glass never swap meshes.
                int slot = BoundMeshCount++;
                filters[slot] = filters[i];
                renderers[slot] = renderers[i];
                originals[slot] = originals[i];
                entries[slot] = entry;
            }
        }

        public void Sample(float distanceSquared, bool forceClose)
        {
            Bind();
            if (forceClose || float.IsNaN(distanceSquared) || float.IsInfinity(distanceSquared) || distanceSquared < 0f)
                targetLevel = 0;
            else if (targetLevel == 0)
                targetLevel = distanceSquared > 55f * 55f ? 2 : distanceSquared > 28f * 28f ? 1 : 0;
            else if (targetLevel == 1)
                targetLevel = distanceSquared < 23f * 23f ? 0 : distanceSquared > 55f * 55f ? 2 : 1;
            else
                targetLevel = distanceSquared < 23f * 23f ? 0 : distanceSquared < 46f * 46f ? 1 : 2;
            Apply(targetLevel, forceClose);
        }

        void Apply(int level, bool includeHidden)
        {
            bool close = level == 0;
            if (brakeCalipers != null && brakeCalipers.activeSelf != close)
                brakeCalipers.SetActive(close);
            if (!bound || state.lookup == null) return;
            for (int i = 0; i < BoundMeshCount; i++)
            {
                MeshFilter filter = filters[i]; var entry = entries[i]; Renderer renderer = renderers[i];
                if (filter == null || entry == null || renderer == null) continue;
                if (!includeHidden && (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)) continue;
                Mesh current = filter.sharedMesh;
                // A later owner of this renderer may replace its geometry. Never overwrite that work.
                if (current != originals[i] && current != entry.lod1 && current != entry.lod2) continue;
                Mesh next = level == 0 ? originals[i] : level == 1 ? entry.lod1 : entry.lod2;
                if (current != next) filter.sharedMesh = next;
            }
        }

        public void Restore()
        {
            targetLevel = 0;
            Apply(0, true);
        }

#if UNITY_EDITOR
        // Explicit synchronous injection is confined to Editor evidence/self-tests.
        // Player code has only the shared asynchronous Resources request above.
        public static void SetLibraryForEditorEvidence(AarisVehicleLodLibrary value)
        {
            if (value == null) { ResetSharedState(); return; }
            TypeState target = StateFor(value.vehicleTypeId);
            if (target == null) throw new System.ArgumentException("Unknown car type in Editor LOD library");
            target.request = null; target.requested = true; Install(target, value);
        }

        public void ForceLevelForEditorEvidence(int level)
        {
            Bind();
            targetLevel = Mathf.Clamp(level, 0, 2); Apply(targetLevel, true);
        }
#endif
    }
}
