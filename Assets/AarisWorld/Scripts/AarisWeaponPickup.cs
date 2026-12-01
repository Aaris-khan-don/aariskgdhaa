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
        // Root is already lifted from the verified floor by the loot world.
        // Keep the source mesh only 2.5 cm higher to avoid Z-fighting without
        // making ground loot look like it is levitating above the terrain.
        private const float ModelFloorClearance = 0.025f;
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
        internal static IEnumerable<AarisWeaponPickup> ActivePickups => activePickups;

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

        private static void DisableImportedColliders(GameObject imported)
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
        private float pendingSpinDegrees;
        // Visible pickups still animate every frame. Once off-screen, native
        // Renderer.isVisible checks are throttled across the streamed loot set.
        private float nextModelVisibilityCheck;
        private bool modelWasVisible;
        private LineRenderer beacon;
        private Camera beaconObserver;
        private float nextBeaconVisibilityCheck;
        private bool reserved, consumed;

        public AarisWeaponSpec Spec => state != null ? state.Spec : null;
        public AarisWeaponState State => state;
        public bool IsConsumed => consumed;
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
        }
        // Non-negative = baked match node; negative = a player-dropped gun.
        public int CandidateIndex => candidateIndex;

        public bool Initialize(AarisWeaponState gunState, int index)
        {
            if (gunState == null || gunState.Spec == null ||
                !gunState.Spec.Valid) return false;
            state = gunState; // Immutable readonly snapshot, no mutable ammo alias.
            candidateIndex = index;
            reserved = consumed = false;
            GameObject prefab = AarisWeaponCatalog.ModelFor(state.Spec);
            if (prefab == null)
            {
                Debug.LogError("Missing local weapon FBX: " + state.Spec.modelResource);
                enabled = false;
                return false;
            }
            var visible = Instantiate(prefab, transform);
            // One hierarchy traversal per streamed pickup: keep its renderers
            // for sizing, centering and visibility-gated spin. On low-memory
            // phones a separate GetComponentInChildren scan was unnecessary.
            modelRenderers = visible.GetComponentsInChildren<Renderer>(true);
            if (modelRenderers.Length == 0)
            {
                Destroy(visible);
                modelRenderers = null;
                enabled = false;
                return false;
            }
            model = visible.transform;
            model.name = "Local " + state.Spec.displayName + " Model";
            // Loot never interferes with player or map physics. Reuse one
            // complete Collider list instead of allocating a new array.
            DisableImportedColliders(visible);
            // The pickup and the held gun reuse the same authored finish.
            AarisWeaponInventory.ApplyTextureAwareWeaponFinish(
                state.Spec, modelRenderers);

            // Measure actual mesh geometry in the pickup root's local space.
            // Unity Renderer.bounds can lag a transform/scale change until a
            // render update, producing giant or underground guns in APKs.
            // Eight transformed corners per renderer are calculated ONCE on
            // spawn, never in the streaming Update hot path.
            model.localPosition = Vector3.zero;
            // Keep floor presentation arbitrary, but preserve the same source
            // forward correction used by the held model before measuring bounds.
            model.localRotation =
                Quaternion.Euler(0f, 0f, -75f) *
                AarisWeaponInventory.ImportedModelRotation(state.Spec);
            if (!AarisWeaponMeshBounds.TryMeasure(transform,
                modelRenderers, out Bounds modelBounds, out Bounds visualBounds))
            {
                Debug.LogError("Aaris: invalid local floor weapon mesh bounds: " +
                    state.Spec.id);
                Destroy(visible);
                modelRenderers = null;
                enabled = false;
                return false;
            }
            float length = Mathf.Max(modelBounds.size.x,
                modelBounds.size.y, modelBounds.size.z);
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
            var visualPivot = new GameObject("Loot centered rotation pivot");
            visualPivot.transform.SetParent(transform, false);
            visualPivot.transform.localPosition = new Vector3(0f,
                ModelFloorClearance + (modelBounds.center.y - visualBounds.min.y) * scale, 0f);
            model.SetParent(visualPivot.transform, true);
            model = visualPivot.transform;

            // Small nonphysical highlight for dark grass; no bright 50m
            // spotlight and no additional real-time mobile lighting.
            // Shader and Material both belong to the shared beacon cache;
            // resolving the same shader per pickup offers no visual benefit.
            Material beaconPaint = AarisLootBeaconMaterial.Get();
            if (beaconPaint != null)
            {
                var lineObject = new GameObject("Loot subtle beacon");
                lineObject.transform.SetParent(transform, false);
                beacon = lineObject.AddComponent<LineRenderer>();
                beacon.useWorldSpace = false;
                beacon.sharedMaterial = beaconPaint;
                beacon.positionCount = 2;
                beacon.SetPosition(0, new Vector3(0f, 0.09f, 0f));
                beacon.SetPosition(1, new Vector3(0f, 0.90f, 0f));
                beacon.startWidth = 0.076f;
                beacon.endWidth = 0.008f;
                beacon.startColor = new Color(0.65f, 0.90f, 1f, 0.73f);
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
            AarisSubjectContacts.Register(transform,
                Vector2.one * Mathf.Clamp(state.Spec.presentationLengthMetres + .15f,.42f,1.25f),
                .42f, 22f);
            return true;
        }

        // Called only for an inactive, previously validated *identical gun*
        // model. No prefab Instantiate, bounds scan or new beacon renderer.
        // Inventory transactions always use the new authoritative gunState;
        // never reuse a consumed/reserved or different-spec pickup.
        internal bool RebindForStreaming(AarisWeaponState gunState, int index)
        {
            if (gameObject.activeSelf || consumed || reserved ||
                gunState == null || gunState.Spec == null ||
                state == null || state.Spec == null ||
                state.Spec.id != gunState.Spec.id ||
                model == null || modelRenderers == null ||
                modelRenderers.Length == 0) return false;
            state = gunState;
            candidateIndex = index;
            reserved = consumed = false;
            pendingSpinDegrees = 0f;
            // This is the original pivot rotation before the pickup spin.
            // Reset only while invisible so camera entry has no stale pose.
            model.localRotation = Quaternion.identity;
            modelWasVisible = false;
            nextModelVisibilityCheck = 0f;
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
            if (beacon != null && Time.unscaledTime >= nextBeaconVisibilityCheck)
            {
                nextBeaconVisibilityCheck = Time.unscaledTime + 0.45f;
                if (beaconObserver == null || !beaconObserver.isActiveAndEnabled)
                    beaconObserver = FindBeaconCamera();
                if (beaconObserver != null && beaconObserver.isActiveAndEnabled)
                {
                    float rangeSq = (beaconObserver.transform.position -
                        transform.position).sqrMagnitude;
                    bool show = beacon.enabled ? rangeSq < 42f * 42f :
                        rangeSq < 36f * 36f;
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
            if (model == null || Time.deltaTime <= 0f) return;
            // Off-screen pickups must not dirty Transform hierarchies every
            // Android frame. Keep elapsed rotation so the mesh resumes at
            // exactly the same orientation when it becomes visible again.
            pendingSpinDegrees += 19f * Time.deltaTime;
            if (pendingSpinDegrees >= 360f)
                pendingSpinDegrees = Mathf.Repeat(pendingSpinDegrees, 360f);
            if (modelRenderers == null) return;
            // Hidden loot would otherwise query every Renderer at 60-120 Hz.
            // Poll off-screen meshes at most once every 0.10s; the original
            // pending-angle accumulator preserves exact spin on reappearance.
            // A visible mesh still updates on EVERY rendered gameplay frame.
            if (!modelWasVisible && Time.unscaledTime < nextModelVisibilityCheck)
                return;
            bool visibleNow = false;
            for (int i = 0; i < modelRenderers.Length; i++)
            {
                Renderer renderer = modelRenderers[i];
                if (renderer == null || !renderer.isVisible) continue;
                visibleNow = true;
                break;
            }
            modelWasVisible = visibleNow;
            if (!visibleNow)
            {
                nextModelVisibilityCheck = Time.unscaledTime + 0.10f;
                return;
            }
            model.Rotate(0f, pendingSpinDegrees, 0f, Space.World);
            pendingSpinDegrees = 0f;
        }

        private void OnEnable()
        {
            // A formerly invisible pickup must be checked on its first
            // re-enabled frame, not inherit an old hidden polling deadline.
            modelWasVisible = false;
            nextModelVisibilityCheck = 0f;
            // A streamed pickup may be temporarily disabled and reenabled.
            if (state != null && model != null && !consumed)
                activePickups.Add(this);
        }

        private void OnDisable()
        {
            activePickups.Remove(this);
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
