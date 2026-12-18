using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Passive match loot. It does not block the player, and the source FBX
    /// lives permanently in Assets/Resources/AarisWeapons/Models.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisWeaponPickup : MonoBehaviour
    {
        // A few millimetres keep the lowest part of the mesh clear of the ground.
        private const float ModelFloorClearance = 0.006f;
        private Vector2 contactSize;
        // One bounded registration per successfully initialized pickup. The HUD can
        // discover nearby visible guns without any scene-wide Find call in Update.
        private static readonly HashSet<AarisWeaponPickup> activePickups =
            new HashSet<AarisWeaponPickup>();
        // Unity's Collider[]-returning overload allocates a new managed array
        // for EACH streamed weapon pickup, even if an imported FBX has none.
        // Pickups initialize serially on the Unity main thread; one shared
        // List<T> overload keeps complete safety filtering with zero result
        // array allocations after occasional retained-capacity promotion.
        private static readonly List<Collider> importedColliderScratch =
            new List<Collider>(8);
        // All streamed pickups share one camera query when the main camera
        // is unavailable during scene transitions or device resume.
        private static Camera sharedBeaconCamera;
        private static float nextSharedCameraLookup;
        internal static HashSet<AarisWeaponPickup>.Enumerator EnumerateActivePickups()
        {
            return activePickups.GetEnumerator();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearPickupRegistry()
        {
            activePickups.Clear();
            importedColliderScratch.Clear();
            sharedBeaconCamera = null;
            nextSharedCameraLookup = 0f;
        }

        private static Camera FindBeaconCamera()
        {
            if (sharedBeaconCamera != null && sharedBeaconCamera.isActiveAndEnabled)
                return sharedBeaconCamera;
            if (Time.unscaledTime < nextSharedCameraLookup) return null;
            nextSharedCameraLookup = Time.unscaledTime + 0.45f;
            sharedBeaconCamera = Camera.main;
            return sharedBeaconCamera != null && sharedBeaconCamera.isActiveAndEnabled
                ? sharedBeaconCamera : null;
        }

        internal static void DisableImportedColliders(GameObject imported)
        {
            importedColliderScratch.Clear();
            try
            {
                imported.GetComponentsInChildren<Collider>(true, importedColliderScratch);
                for (int i = 0; i < importedColliderScratch.Count; i++)
                {
                    Collider collider = importedColliderScratch[i];
                    if (collider != null) collider.enabled = false;
                }
            }
            finally
            {
                // Never retain unloaded FBX/component references in a global
                // scratch list across stream and low-memory unload cycles.
                importedColliderScratch.Clear();
            }
        }

        private AarisWeaponState state;
        private int candidateIndex;
        private Transform model;
        private Renderer[] modelRenderers;
        private Vector3 importedScale;
        private AarisWeaponSpec fittedSpec;
        private UnityEngine.Rendering.ShadowCastingMode[] importedShadows;
        private LineRenderer beacon;
        private AarisLootBeaconBatch beaconBatch;
        private bool inBatch;
        private Camera beaconObserver;
        private float nextBeaconVisibilityCheck;
        private bool reserved, consumed;

        public AarisWeaponSpec Spec => state != null ? state.Spec : null;
        public AarisWeaponState State => state;
        public bool IsConsumed => consumed;
        internal bool CanRetireForRoom => candidateIndex >= 0 && !reserved && !consumed;
        public bool TryReserve()
        {
            if (reserved || consumed || state == null) return false;
            reserved = true;
            return true;
        }
        public void ReleaseReservation()
        {
            if (!consumed) reserved = false;
        }
        public void CommitConsumed()
        {
            consumed = true;
            reserved = false;
            HideBeacon();
        }
        // Non-negative = baked match node; negative = a player-dropped gun.
        public int CandidateIndex => candidateIndex;

        internal bool HasFloorModel => model != null;

        // The landing fallback commits or rolls back before the next render.
        // It needs a reservable pickup, but only the held FBX will ever draw.
        internal bool BindNewPickup(AarisWeaponState gunState, int index)
        {
            if (gunState == null || gunState.Spec == null ||
                !gunState.Spec.Valid) return false;
            state = gunState; // Immutable readonly snapshot, no mutable ammo alias.
            candidateIndex = index;
            reserved = consumed = false;
            return true;
        }

        public bool Initialize(AarisWeaponState gunState, int index)
        {
            if (!BindNewPickup(gunState, index)) return false;
            GameObject prefab = AarisWeaponCatalog.ModelFor(state.Spec);
            if (prefab == null)
            {
                Debug.LogError("Missing local weapon FBX: " + state.Spec.modelResource);
                enabled = false;
                return false;
            }
            var visible = Instantiate(prefab, transform);
            // Use the same renderer inventory for the finish, bounds and pool checks.
            modelRenderers = visible.GetComponentsInChildren<Renderer>(true);
            if (modelRenderers.Length == 0)
            {
                Destroy(visible);
                modelRenderers = null;
                enabled = false;
                return false;
            }
            model = visible.transform;
            importedScale = model.localScale;
            fittedSpec = state.Spec;
            model.name = "Local " + state.Spec.displayName + " Model";
            // Loot never interferes with player or map physics. Reuse one
            // complete Collider list instead of allocating a new array.
            DisableImportedColliders(visible);
            // The pickup and the held gun reuse the same authored finish.
            AarisWeaponInventory.ApplyTextureAwareWeaponFinish(
                state.Spec, modelRenderers);
            // Suppress tiny shadow casters on the floor instance only. Keep
            // the original prefab, shared finish and held model untouched.
            if (AarisMobileStreamingFrameGate.IsConstrainedDevice())
            {
                importedShadows = new UnityEngine.Rendering.ShadowCastingMode[modelRenderers.Length];
                for (int i = 0; i < modelRenderers.Length; i++)
                {
                    Renderer part = modelRenderers[i];
                    if (part != null)
                    {
                        importedShadows[i] = part.shadowCastingMode;
                        part.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    }
                }
            }

            // Measure actual mesh geometry in the pickup root's local space.
            // Unity Renderer.bounds can lag a transform/scale change until a
            // render update, producing giant or underground guns in APKs.
            // Eight transformed corners per renderer are calculated ONCE on
            // spawn, never in the streaming Update hot path.
            model.localPosition = Vector3.zero;
            // Roll the weapon onto its side after correcting its imported axes.
            // The pickup root already follows the sampled support plane.
            model.localRotation =
                Quaternion.Euler(0f, 0f, -86f) *
                AarisWeaponInventory.ImportedModelRotation(state.Spec);
            if (!MeasureModel(out Bounds modelBounds, out Bounds visualBounds))
            {
                Debug.LogError("Aaris: invalid local floor weapon mesh bounds: " +
                    state.Spec.id);
                Destroy(visible);
                modelRenderers = null;
                enabled = false;
                return false;
            }
            float length = Mathf.Max(modelBounds.size.x,
                Mathf.Max(modelBounds.size.y, modelBounds.size.z));
            if (length < 0.001f)
            {
                Destroy(visible);
                modelRenderers = null;
                enabled = false;
                return false;
            }
            float scale = Mathf.Clamp(state.Spec.presentationLengthMetres / length,
                0.0000001f, 10f);
            model.localScale *= scale;
            // The body controls length and horizontal centering. The full
            // silhouette controls floor contact, including any fitted optic.
            model.localPosition = new Vector3(
                -modelBounds.center.x * scale,
                ModelFloorClearance - visualBounds.min.y * scale,
                -modelBounds.center.z * scale);
            // Keep a small near-range marker for loot hidden in tall grass.
            // Ground contact for the model uses the existing instanced shadow batch.
            // Standalone pickups and unsupported shaders retain the original line.
            if (transform.parent != null)
                transform.parent.TryGetComponent(out beaconBatch);
            Material beaconPaint = beaconBatch != null ? null : AarisLootBeaconMaterial.Get();
            if (beaconPaint != null)
            {
                var lineObject = new GameObject("Loot subtle beacon");
                lineObject.transform.SetParent(transform, false);
                beacon = lineObject.AddComponent<LineRenderer>();
                beacon.useWorldSpace = false;
                beacon.sharedMaterial = beaconPaint;
                beacon.positionCount = 2;
                beacon.SetPosition(0, new Vector3(0f, 0.05f, 0f));
                beacon.SetPosition(1, new Vector3(0f, 0.32f, 0f));
                beacon.startWidth = 0.04f;
                beacon.endWidth = 0.010f;
                beacon.startColor = new Color(0.46f, 0.89f, 1f, 0.92f);
                beacon.endColor = new Color(0.38f, 0.76f, 0.90f, 0f);
                beacon.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                beacon.receiveShadows = false;
                beacon.alignment = LineAlignment.View;
                beacon.enabled = false; // camera/range validation first
            }
            beaconObserver = FindBeaconCamera();
            nextBeaconVisibilityCheck = Time.unscaledTime +
                Mathf.Abs(index % 9) * 0.05f;
            activePickups.Add(this);
            contactSize = new Vector2(
                Mathf.Max(.19f, visualBounds.size.x * scale + .08f),
                Mathf.Max(.28f, visualBounds.size.z * scale + .16f));
            AarisSubjectContacts.Register(transform, contactSize, .14f, 22f);
            return true;
        }

        private bool MeasureModel(out Bounds body, out Bounds visual) =>
            AarisWeaponMeshBounds.TryMeasure(transform, modelRenderers, out body, out visual);

        // Measure in hand orientation while the reservation still owns the
        // hierarchy. A rejected equip must leave an intact pickup at its
        // original pose. Never transfer a pooled look-alike by ID alone.
        internal bool TryMeasureForHand(AarisWeaponState incoming, out Bounds body, out Bounds visual)
        {
            body = visual = default;
            if (!reserved || consumed || incoming == null || !ReferenceEquals(state, incoming) ||
                !ReferenceEquals(fittedSpec, incoming.Spec) || model == null ||
                model.parent != transform || !model.gameObject.activeInHierarchy ||
                modelRenderers == null || modelRenderers.Length == 0) return false;
            foreach (var part in modelRenderers)
                if (part == null || !part.transform.IsChildOf(model)) return false;

            Vector3 scale = model.localScale;
            model.GetLocalPositionAndRotation(out var position, out var rotation);
            try
            {
                model.localScale = importedScale;
                model.SetLocalPositionAndRotation(Vector3.zero, AarisWeaponInventory.ImportedModelRotation(fittedSpec));
                return MeasureModel(out body, out visual);
            }
            finally
            {
                model.localScale = scale;
                model.SetLocalPositionAndRotation(position, rotation);
            }
        }

        // Called synchronously after measurement and weapon configuration.
        // Only the model moves. Beacon, contact, floor ID and reservation
        // remain on the pickup for the world's normal transaction commit.
        internal Transform TransferModelTo(Transform owner, float scale, Vector3 offset)
        {
            Transform held = model;
            held.SetParent(owner, false);
            held.SetAsFirstSibling();
            held.localScale = importedScale * scale;
            held.SetLocalPositionAndRotation(offset, AarisWeaponInventory.ImportedModelRotation(fittedSpec));
            if (importedShadows != null)
                for (int i = 0; i < modelRenderers.Length; i++)
                    modelRenderers[i].shadowCastingMode = importedShadows[i];
            model = null;
            modelRenderers = null;
            importedShadows = null;
            return held;
        }

        // Called only for an inactive, previously validated *identical gun*
        // model. No prefab Instantiate, bounds scan or new beacon renderer.
        // Inventory transactions always use the new authoritative gunState;
        // a consumed visual requires a different record ID, so its old floor
        // gun cannot be resurrected. Reservations and spec changes are rejected.
        internal bool RebindForStreaming(AarisWeaponState gunState, int index)
        {
            if (gameObject.activeSelf || reserved ||
                (consumed && index == candidateIndex) ||
                gunState == null || gunState.Spec == null ||
                state == null || state.Spec == null ||
                state.Spec.id != gunState.Spec.id ||
                model == null || modelRenderers == null ||
                modelRenderers.Length == 0) return false;
            state = gunState;
            candidateIndex = index;
            reserved = consumed = false;
            nextBeaconVisibilityCheck = 0f;
            beaconObserver = null;
            return true;
        }

        private void Update()
        {
            // The subtle beam matters only around reachable loot. Far beams
            // consume a transparent draw call per pickup on tile-based mobile GPUs.
            // Hysteresis and a 0.45s sampling interval prevent toggle thrash while
            // leaving the actual gun models, collision, persistence and pickup
            // range completely unchanged. No new materials or scene objects.
            if (Time.unscaledTime >= nextBeaconVisibilityCheck && (beaconBatch != null || beacon != null))
            {
                nextBeaconVisibilityCheck = Time.unscaledTime + 0.45f;
                if (beaconObserver == null || !beaconObserver.isActiveAndEnabled)
                    beaconObserver = FindBeaconCamera();
                if (beaconBatch != null)
                {
                    float limit = inBatch ? 16f : 13f;
                    bool near = !consumed && beaconObserver != null && beaconObserver.isActiveAndEnabled &&
                        (beaconObserver.transform.position - transform.position).sqrMagnitude < limit * limit;
                    if (inBatch != near)
                    {
                        inBatch = near;
                        beaconBatch.SetVisible(this, near);
                    }
                    return;
                }
                if (!consumed && beaconObserver != null && beaconObserver.isActiveAndEnabled)
                {
                    float rangeSq = (beaconObserver.transform.position -
                        transform.position).sqrMagnitude;
                    bool show = beacon.enabled ? rangeSq < 16f * 16f :
                        rangeSq < 13f * 13f;
                    if (beacon.enabled != show) beacon.enabled = show;
                }
                else if (beacon.enabled)
                {
                    // When no active gameplay camera exists (loading,
                    // transitions), never leave 40 stray transparent lines
                    // drawing on mobile until a replacement camera appears.
                    beacon.enabled = false;
                }
            }
        }

        private void OnEnable()
        {
            // A streamed pickup may be temporarily disabled and reenabled.
            if (state != null && model != null && !consumed)
            {
                activePickups.Add(this);
                AarisSubjectContacts.Register(transform, contactSize, .14f, 22f);
            }
        }

        private void OnDisable()
        {
            AarisSubjectContacts.Unregister(transform);
            activePickups.Remove(this);
            HideBeacon();
        }

        private void HideBeacon()
        {
            if (inBatch && beaconBatch != null) beaconBatch.SetVisible(this, false);
            inBatch = false;
            if (beacon != null) beacon.enabled = false;
            // Beacon material is shared and owned by the global cache.
        }
    }

    /// <summary>
    /// Exact imported weapon geometry bounds, independent of Renderer.bounds
    /// update timing after Transform scaling or animation graph evaluation.
    /// Called once per new floor pickup or hand equip; zero frame hotpath cost.
    /// </summary>
    internal static class AarisWeaponMeshBounds
    {
        internal static bool TryMeasure(Transform root, Renderer[] renderers,
            out Bounds bounds, out Bounds visualBounds)
        {
            bounds = default;
            visualBounds = default;
            if (root == null || renderers == null) return false;

            Bounds attachmentBounds = default;
            bool found = false;
            bool foundAttachment = false;
            Matrix4x4 worldToRoot = root.worldToLocalMatrix;
            foreach (var renderer in renderers)
            {
                // A valid mesh asset alone does not make a visible pickup.
                if (renderer == null || !renderer.enabled ||
                    renderer.forceRenderingOff ||
                    !renderer.gameObject.activeInHierarchy) continue;

                Bounds partBounds;
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    if (skinned.sharedMesh == null ||
                        skinned.sharedMesh.vertexCount <= 0) continue;
                    partBounds = MeasurePart(skinned.localBounds,
                        worldToRoot * renderer.transform.localToWorldMatrix);
                }
                else if (renderer is MeshRenderer)
                {
                    var meshFilter = renderer.GetComponent<MeshFilter>();
                    if (meshFilter == null || meshFilter.sharedMesh == null ||
                        meshFilter.sharedMesh.vertexCount <= 0) continue;

                    // Retain the original per-part corners through the bake.
                    // One merged local AABB would overestimate a rotated gun.
                    var baked = renderer.GetComponent<AarisBakedWeaponBounds>();
                    if (baked == null)
                        partBounds = MeasurePart(meshFilter.sharedMesh.bounds,
                            worldToRoot * renderer.transform.localToWorldMatrix);
                    else if (!baked.TryMeasure(root, meshFilter.sharedMesh, out partBounds))
                        return false;
                }
                else continue;

                if (renderer.GetComponent<AarisWeaponAttachmentVisual>() != null)
                    Include(ref attachmentBounds, ref foundAttachment, partBounds);
                else
                    Include(ref bounds, ref found, partBounds);
            }

            if (!found) return false;
            visualBounds = bounds;
            if (foundAttachment) visualBounds.Encapsulate(attachmentBounds);
            return bounds.size.sqrMagnitude > 0.000001f;
        }

        private static Bounds MeasurePart(Bounds bounds, Matrix4x4 toRoot)
        {
            Vector3 center = bounds.center;
            Vector3 extent = bounds.extents;
            var measured = new Bounds(toRoot.MultiplyPoint3x4(bounds.min), Vector3.zero);
            for (int corner = 1; corner < 8; corner++)
            {
                Vector3 local = center + new Vector3(
                    (corner & 1) == 0 ? -extent.x : extent.x,
                    (corner & 2) == 0 ? -extent.y : extent.y,
                    (corner & 4) == 0 ? -extent.z : extent.z);
                measured.Encapsulate(toRoot.MultiplyPoint3x4(local));
            }
            return measured;
        }

        private static void Include(ref Bounds bounds, ref bool found, Bounds part)
        {
            if (!found)
            {
                bounds = part;
                found = true;
                return;
            }
            bounds.Encapsulate(part.min);
            bounds.Encapsulate(part.max);
        }
    }

    internal static class AarisLootBeaconMaterial
    {
        private static Material shared;
        internal static Material Get()
        {
            // Resolve and allocate just ONCE for all currently streamed and
            // later re-streamed weapons. Preserve original URP/Unlit preference
            // and Sprites fallback when the current pipeline is unavailable.
            if (shared != null) return shared;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) shader = AarisShaderCache.Find("Sprites/Default");
            if (shader == null) shader = AarisShaderCache.Find("Universal Render Pipeline/Unlit");
            if (shader == null) return null;
            shared = new Material(shader) { name = "Aaris Loot Beacon Shared" };
            if (shared.HasProperty("_Surface")) shared.SetFloat("_Surface", 1f);
            if (shared.HasProperty("_Blend")) shared.SetFloat("_Blend", 0f);
            if (shared.HasProperty("_SrcBlend")) shared.SetFloat("_SrcBlend",
                (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (shared.HasProperty("_DstBlend")) shared.SetFloat("_DstBlend",
                (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (shared.HasProperty("_ZWrite")) shared.SetFloat("_ZWrite", 0f);
            shared.SetOverrideTag("RenderType", "Transparent");
            shared.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            shared.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            if (shared.HasProperty("_BaseColor"))
                shared.SetColor("_BaseColor", Color.white);
            if (shared.HasProperty("_Color")) shared.SetColor("_Color", Color.white);
            return shared;
        }
    }
}
