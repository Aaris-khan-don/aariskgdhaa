using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // Due contacts keep FIFO ownership until serviced. A fixed LateUpdate
    // order must not let the first visible rigs repeatedly consume every
    // probe while the remaining actors never observe their support floor.
    // Queue entries are roster indices, so a retired actor is not retained.
    internal sealed class AarisRivalFootProbeQueue
    {
        private const int ProbesPerFrame = 3, InspectionsPerFrame = 12;
        private readonly int[] slots;
        private readonly bool[] queued;
        private int head, count, inspectedFrame = -1, inspected;
        private static int probeFrame = -1, probes;

        internal AarisRivalFootProbeQueue(int capacity)
        {
            slots = new int[capacity];
            queued = new bool[capacity];
        }

        internal void Enqueue(int slot)
        {
            if ((uint)slot >= slots.Length || queued[slot]) return;
            slots[(head + count) % slots.Length] = slot;
            queued[slot] = true;
            count++;
        }

        internal bool TryTake(int frame, out int slot)
        {
            slot = -1;
            if (probeFrame != frame) { probeFrame = frame; probes = 0; }
            if (inspectedFrame != frame) { inspectedFrame = frame; inspected = 0; }
            if (count == 0 || probes >= ProbesPerFrame || inspected >= InspectionsPerFrame) return false;
            slot = slots[head];
            head = (head + 1) % slots.Length;
            count--;
            queued[slot] = false;
            inspected++;
            return true;
        }

        // A discarded hidden/dead/airborne request spends no physics budget.
        // Actual queries share the original global three-per-frame ceiling,
        // including a same-frame handover between two scene directors.
        internal void RecordProbe() { probes++; }
    }

    public sealed partial class AarisOfflineBRDirector
    {
        private readonly AarisRivalFootProbeQueue rivalFootProbeQueue = new AarisRivalFootProbeQueue(RivalCount);

        internal void RequestRivalFootProbe(int slot, AarisOfflineRival rival, float now)
        {
            if ((uint)slot >= RivalCount || !ReferenceEquals(rivals[slot], rival)) return;
            rivalFootProbeQueue.Enqueue(slot);
            int frame = Time.frameCount;
            while (rivalFootProbeQueue.TryTake(frame, out int next))
            {
                AarisOfflineRival candidate = rivals[next];
                if (candidate != null && candidate.TryRefreshRivalFootSupport(now))
                    rivalFootProbeQueue.RecordProbe();
            }
        }

        // Native weapon art is resolved once during match loading. A bot owns
        // only three prewarmed Transform handles. Visible rigs submit shared
        // meshes directly; no hundreds of dormant native Renderers or equip-time
        // renderer/material-array mutations are needed across the 100 slots.
        internal sealed class RivalWeaponLayout
        {
            internal Mesh[] meshes;
            internal Material[][] materials;
            internal Vector3[] positions, scales;
            internal Quaternion[] rotations;
            internal Matrix4x4[] matrices;
            internal Vector3 muzzle;
            internal readonly RivalInstances poses = new RivalInstances();
        }

        // Collect final poses from live and falling rigs before the director
        // submits them. Late or mismatched layers still draw individually.
        internal sealed class RivalInstances
        {
            internal readonly Matrix4x4[] roots = new Matrix4x4[RivalCount];
            internal int count, layer, frame = -1;

            internal bool Add(Matrix4x4 pose, int renderLayer, int current)
            {
                if (frame != current) { frame = current; count = 0; }
                if (count == 0) layer = renderLayer;
                if (layer != renderLayer || count == roots.Length) return false;
                roots[count++] = pose;
                return true;
            }
        }

        private readonly RivalInstances helmetPoses = new RivalInstances();
        private readonly Matrix4x4[] partPoses = new Matrix4x4[RivalCount];
        private int submittedFrame = -1, pendingFrame = -1;
        private bool canInstanceGear;
        internal int GearDrawsSaved { get; private set; }

        // Read during the next Update alongside the completed frame counters.
        // Counts avoided C# submissions. GPU pass counts come from the profiler.
        internal static int PreviousGearSavings => activeDirector != null &&
            activeDirector.submittedFrame == Time.frameCount - 1 ? activeDirector.GearDrawsSaved : 0;

        internal bool QueueRivalGear(RivalWeaponLayout weapon, Matrix4x4 pose, int layer)
        {
            int frame = Time.frameCount;
            if (!canInstanceGear || submittedFrame == frame || !isActiveAndEnabled) return false;
            pendingFrame = frame;
            return (weapon == null ? helmetPoses : weapon.poses).Add(pose, layer, frame);
        }

        private void DrawGearPart(Mesh mesh, int part, Material material, ShadowCastingMode shadows,
            RivalInstances poses, Matrix4x4[] transforms)
        {
            if (material == null || mesh == null) return;
            // Transparent parts require individual sorting. Keep the fallback
            // for replacement art and for singletons without an instanced variant.
            if (poses.count < 2 || !material.enableInstancing || material.renderQueue > 2500)
            {
                for (int i = 0; i < poses.count; i++)
                    Graphics.DrawMesh(mesh, transforms[i], material, poses.layer, null, part, null, shadows, true);
                return;
            }
            var render = new RenderParams(material)
            {
                layer = poses.layer, shadowCastingMode = shadows, receiveShadows = true,
                lightProbeUsage = LightProbeUsage.BlendProbes
            };
            Graphics.RenderMeshInstanced(render, mesh, part, transforms, poses.count);
            GearDrawsSaved += poses.count - 1;
        }

        private void SubmitRivalGear()
        {
            int frame = submittedFrame = Time.frameCount;
            GearDrawsSaved = 0;
            if (pendingFrame != frame) return;
            if (helmetPoses.frame == frame)
                DrawGearPart(rivalHelmetMesh, 0, rivalHelmetMaterial, ShadowCastingMode.On,
                    helmetPoses, helmetPoses.roots);

            foreach (var pair in rivalWeaponLayouts)
            {
                RivalWeaponLayout layout = pair.Value;
                RivalInstances poses = layout.poses;
                if (poses.frame != frame) continue;
                for (int i = 0; i < layout.meshes.Length; i++)
                {
                    Mesh mesh = layout.meshes[i];
                    if (mesh == null) continue;
                    Material[] materials = layout.materials[i];
                    for (int j = 0; j < poses.count; j++)
                        partPoses[j] = poses.roots[j] * layout.matrices[i];
                    int count = Mathf.Min(mesh.subMeshCount, materials.Length);
                    for (int j = 0; j < count; j++)
                        DrawGearPart(mesh, j, materials[j], ShadowCastingMode.Off, poses, partPoses);
                }
            }
        }

        private readonly Dictionary<string, RivalWeaponLayout> rivalWeaponLayouts =
            new Dictionary<string, RivalWeaponLayout>(System.StringComparer.Ordinal);
        private GameObject rivalWeaponTemplates;
        private int rivalWeaponPartCapacity;
        private bool rivalWeaponLayoutsReady;
        private bool rivalBodyFitReady, rivalNaturalJog;
        internal float RivalIdleSpinePitch { get; private set; }
        internal float RivalLegSurfaceRadius { get; private set; }
        internal float RivalJogSpinePitch { get; private set; }
        internal float RivalWalkSpinePitch { get; private set; }
        internal float RivalWalkGroundOffset { get; private set; }
        internal float RivalWalkPhaseOffset { get; private set; }
        internal AnimationClip RivalWalk { get; private set; }
        internal float RivalSprintSpinePitch { get; private set; }
        internal float RivalSprintGroundOffset { get; private set; }
        internal float RivalSprintPhaseOffset { get; private set; }
        internal AnimationClip RivalSprint { get; private set; }
        private AnimationClip pendingWalk, pendingSprint;
        internal bool RivalUsesNaturalJog => rivalNaturalJog;
        private Vector3 rivalBodyScale, rivalBodyPosition;
        private Quaternion rivalBodyRotation;
        private float rivalIdleLeftAnkle, rivalIdleRightAnkle;
        private Vector3 rivalIdleLeftSoleUp, rivalIdleRightSoleUp;
        private float rivalRunGroundOffset, rivalRunCycleMinimumGap, rivalRunCycleMaximumGap;
        private float rivalRunRawCycleMinimumGap, rivalRunRawCycleMaximumGap;
        private int rivalRunCalibrationSamples;
        internal float RivalRunGroundOffset => rivalRunGroundOffset;

        private IEnumerator PrewarmRivalHeldWeapons()
        {
            if (rivalWeaponLayoutsReady) yield break;
            while (!AarisWeaponCatalog.Ready) yield return null;
            if (rivalPresentation == null) rivalPresentation = new AarisRivalPresentation(RivalCount);
            yield return PrewarmRivalNaturalLocomotion();
            yield return PrewarmRivalHeadgear();
            yield return PrewarmRivalBodyFit();
            yield return PrewarmRivalHeadQueries();
            IReadOnlyList<AarisWeaponSpec> specs = AarisWeaponCatalog.LoadedSpecs;
            rivalWeaponTemplates = new GameObject("Prewarmed rival weapon templates");
            rivalWeaponTemplates.transform.SetParent(transform, false);
            rivalWeaponTemplates.SetActive(false);
            for (int index = 0; index < specs.Count; index++)
            {
                AarisWeaponSpec spec = specs[index];
                if (spec == null || rivalWeaponLayouts.ContainsKey(spec.id)) continue;
#if UNITY_ANDROID && !UNITY_EDITOR
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
                GameObject prefab = AarisWeaponCatalog.ModelFor(spec);
                if (prefab == null) continue;
                var root = new GameObject("Prepared rival weapon");
                root.transform.SetParent(rivalWeaponTemplates.transform, false);
                GameObject model = Instantiate(prefab, root.transform, false);
                foreach (Collider collider in model.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (Rigidbody body in model.GetComponentsInChildren<Rigidbody>(true))
                { body.isKinematic = true; body.detectCollisions = false; }
                // Imported art can retain an optional vendor script whose
                // assembly is absent from a player. Unity returns a null slot
                // for that component; it must not abort match prewarming.
                foreach (MonoBehaviour behaviour in model.GetComponentsInChildren<MonoBehaviour>(true))
                    if (behaviour != null) behaviour.enabled = false;
                Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
                AarisWeaponInventory.ApplyTextureAwareWeaponFinish(spec, renderers);
                model.transform.localRotation = AarisWeaponInventory.ImportedModelRotation(spec);
                // The common bounds utility deliberately rejects inactive
                // pickups. Expose only this stripped template synchronously
                // for measurement; it is dormant again before any frame yield.
                Bounds bounds;
                bool measured;
                root.transform.SetParent(transform, false);
                try { measured = AarisWeaponMeshBounds.TryMeasure(root.transform, renderers, out bounds, out _); }
                finally { root.transform.SetParent(rivalWeaponTemplates.transform, false); }
                if (!measured) continue;
                float longest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
                if (longest <= .0001f || float.IsInfinity(longest)) continue;
                float scale = Mathf.Clamp(spec.presentationLengthMetres / longest, .0000001f, 10f) * spec.handScale;
                model.transform.localScale *= scale;
                model.transform.localPosition = new Vector3(0f, -.025f, spec.presentationLengthMetres * .22f) - bounds.center * scale;
                MeshFilter[] filters = model.GetComponentsInChildren<MeshFilter>(true);
                var meshes = new List<Mesh>(); var materials = new List<Material[]>();
                var positions = new List<Vector3>(); var rotations = new List<Quaternion>(); var scales = new List<Vector3>();
                foreach (MeshFilter filter in filters)
                {
                    MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                    if (filter.sharedMesh == null || renderer == null || !renderer.enabled || renderer.forceRenderingOff) continue;
                    bool activePart = true;
                    for (Transform node = filter.transform; node != null; node = node.parent)
                    {
                        if (!node.gameObject.activeSelf) { activePart = false; break; }
                        if (node == root.transform) break;
                    }
                    if (!activePart) continue;
                    meshes.Add(filter.sharedMesh); materials.Add(renderer.sharedMaterials);
                    positions.Add(root.transform.InverseTransformPoint(filter.transform.position));
                    rotations.Add(Quaternion.Inverse(root.transform.rotation) * filter.transform.rotation);
                    Vector3 parentScale = root.transform.lossyScale, partScale = filter.transform.lossyScale;
                    scales.Add(new Vector3(partScale.x / parentScale.x, partScale.y / parentScale.y, partScale.z / parentScale.z));
                }
                if (meshes.Count > 0)
                {
                    var matrices = new Matrix4x4[meshes.Count];
                    for (int i = 0; i < matrices.Length; i++) matrices[i] = Matrix4x4.TRS(positions[i], rotations[i], scales[i]);
                    rivalWeaponLayouts.Add(spec.id, new RivalWeaponLayout {
                        meshes = meshes.ToArray(), materials = materials.ToArray(), positions = positions.ToArray(),
                        rotations = rotations.ToArray(), scales = scales.ToArray(), matrices = matrices,
                        muzzle = new Vector3(0f, .015f, spec.presentationLengthMetres * .22f + bounds.extents.z * scale) });
                    rivalWeaponPartCapacity = Mathf.Max(rivalWeaponPartCapacity, meshes.Count);
                }
                // Preserve the disabled template until scene disposal; no
                // deferred Destroy work spills into the first combat frames.
                yield return null;
            }
            canInstanceGear = SystemInfo.supportsInstancing;
            rivalWeaponLayoutsReady = true;
        }

        private IEnumerator PrewarmRivalNaturalLocomotion()
        {
            ResolveRivalAssets(out _, out _, out _, out _);
#if UNITY_ANDROID && !UNITY_EDITOR
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
            // The player and rivals share the same native 100STYLE clips.
            // Only admit additional gaits once their offsets have been measured.
            AnimationClip[] clips = Resources.LoadAll<AnimationClip>("AarisMocap/mocap_locomotion");
            AnimationClip jog = AarisCharacterVisual.FindMocapClip(clips, "mocap_jog");
            if (IsUsableRivalClip(jog))
            {
                rivalRun = jog;
                rivalNaturalJog = true;
                pendingWalk = AarisCharacterVisual.FindMocapClip(clips, "mocap_walk");
                pendingSprint = AarisCharacterVisual.FindMocapClip(clips, "mocap_run");
            }
            // Keep native clip import and actual rig construction on separate
            // loading frames, never on a camera-entry or combat callback.
            yield return null;
        }

        private IEnumerator PrewarmRivalBodyFit()
        {
            if (rivalBodyFitReady) yield break;
#if UNITY_ANDROID && !UNITY_EDITOR
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
            ResolveRivalAssets(out GameObject prefab, out Avatar avatar, out AnimationClip idle, out _);
            if (prefab == null || avatar == null || !avatar.isHuman || idle == null) yield break;
            GameObject rig = null;
            PlayableGraph warmup = default;
            bool prepared = false;
            try
            {
                rig = Instantiate(prefab, transform, false);
                rig.name = "Prewarmed native rival rig";
                rig.transform.localPosition = Vector3.zero;
                Renderer[] renderers = rig.GetComponentsInChildren<Renderer>(true);
                PrepareImportedRival(rig, renderers);
                // Keep the calibration rig invisible throughout all loading
                // frames, including the first native bake and the head fit.
                bool[] authoredVisibility = new bool[renderers.Length];
                for (int i = 0; i < renderers.Length; i++)
                {
                    authoredVisibility[i] = renderers[i].forceRenderingOff;
                    renderers[i].forceRenderingOff = true;
                }
                Animator animator = rig.GetComponentInChildren<Animator>(true);
                if (animator == null) animator = rig.AddComponent<Animator>();
                animator.avatar = avatar; animator.applyRootMotion = false; animator.stabilizeFeet = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                AarisOfflineRival.FitRivalTemplate(rig.transform, animator);
                // Do not stack full-body mesh baking on the instantiate frame.
                yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
                warmup = PlayableGraph.Create("Aaris loading rival body calibration");
                warmup.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                AnimationClipPlayable idlePose = AnimationClipPlayable.Create(warmup, idle);
                idlePose.SetApplyFootIK(false);
                AnimationPlayableOutput output = AnimationPlayableOutput.Create(warmup, "Native idle fit", animator);
                output.SetSourcePlayable(idlePose);
                warmup.Play(); warmup.Evaluate(.01f);
                FitAnimatedRivalBody(rig.transform, animator, renderers);
                try
                {
                    if (rivalRun != null && rivalBodyFitReady)
                    {
                        // This Humanoid jog can retarget its root higher than
                        // idle. Native QA found an entire run cycle outside the
                        // live foot solver's supported stance range.
                        // Measure that constant clip-origin difference once while
                        // loading; do not erase the gait's real flight/bob each frame.
                        Transform left = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                        Transform right = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                        if (left != null && right != null)
                        {
                            // Match a real passive-rig admission: Rebind at
                            // the fitted scale, evaluate the same locomotion
                            // mixer, then restore the cached visual root just
                            // as BuildVisual/SynchronizeAnimationPose and
                            // LateUpdate do. A direct clip before Rebind has a
                            // different Humanoid root/body-space solution.
                            animator.Rebind();
                            bool hasWalk = IsUsableRivalClip(pendingWalk);
                            bool hasSprint = hasWalk && IsUsableRivalClip(pendingSprint);
                            int inputs = hasSprint ? 4 : hasWalk ? 3 : 2;
                            AnimationMixerPlayable fitMixer = AnimationMixerPlayable.Create(warmup, inputs);
                            AnimationClipPlayable runPose = AnimationClipPlayable.Create(warmup, rivalRun);
                            runPose.SetSpeed(0d); runPose.SetApplyFootIK(false);
                            warmup.Connect(idlePose, 0, fitMixer, 0);
                            warmup.Connect(runPose, 0, fitMixer, 1);
                            for (int port = 2; port < inputs; port++)
                            {
                                var extra = AnimationClipPlayable.Create(warmup, port == 2 ? pendingWalk : pendingSprint);
                                extra.SetSpeed(0d); extra.SetApplyFootIK(false);
                                warmup.Connect(extra, 0, fitMixer, port);
                                fitMixer.SetInputWeight(port, 0f);
                            }
                            fitMixer.SetInputWeight(0, 1f); fitMixer.SetInputWeight(1, 0f);
                            output.SetSourcePlayable(fitMixer); warmup.Evaluate(0f);
                            rig.transform.localPosition = rivalBodyPosition;
                            rig.transform.localRotation = rivalBodyRotation;
                            rig.transform.localScale = rivalBodyScale;
                            rivalIdleLeftAnkle = Mathf.Clamp(left.position.y - transform.position.y, .03f, .28f);
                            rivalIdleRightAnkle = Mathf.Clamp(right.position.y - transform.position.y, .03f, .28f);
                            rivalIdleLeftSoleUp = Quaternion.Inverse(left.rotation) * transform.up;
                            rivalIdleRightSoleUp = Quaternion.Inverse(right.rotation) * transform.up;
                            fitMixer.SetInputWeight(0, 0f); fitMixer.SetInputWeight(1, 1f);
                            rivalRunCycleMinimumGap = float.PositiveInfinity;
                            rivalRunCycleMaximumGap = float.NegativeInfinity;
                            rivalRunRawCycleMinimumGap = float.PositiveInfinity;
                            rivalRunRawCycleMaximumGap = float.NegativeInfinity;
                            try
                            {
                                yield return null;
                                Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                                Transform spine = animator.GetBoneTransform(HumanBodyBones.Spine);
                                Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
                                bool sampleSpine = hips != null && spine != null && head != null;
                                // Align all cycles by the left boot's maximum
                                // lead so a crossfade never swaps the planted leg.
                                float jogLeadPhase = 0f;
                                for (int port = 1; port < inputs; port++)
                                {
                                    bool jogging = port == 1;
                                    if (!jogging)
                                    {
                                        fitMixer.SetInputWeight(port - 1, 0f);
                                        fitMixer.SetInputWeight(port, 1f);
                                    }
                                    var pose = (AnimationClipPlayable)fitMixer.GetInput(port);
                                    float length = pose.GetAnimationClip().length;
                                    int samples = jogging ? 32 : 16;
                                    float minGap = float.PositiveInfinity, maxLead = float.NegativeInfinity, leadPhase = 0f;
                                    Vector3 lower = Vector3.zero, upper = Vector3.zero;
                                    for (int sample = 0; sample < samples; sample++)
                                    {
#if UNITY_ANDROID && !UNITY_EDITOR
                                        if ((sample & 3) == 0)
                                            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
                                        float phase = sample / (float)samples;
                                        pose.SetTime(length * phase);
                                        warmup.Evaluate(.001f);
                                        if (jogging)
                                        {
                                            float rawGap = Mathf.Min(left.position.y - transform.position.y - rivalIdleLeftAnkle,
                                                right.position.y - transform.position.y - rivalIdleRightAnkle);
                                            rivalRunRawCycleMinimumGap = Mathf.Min(rivalRunRawCycleMinimumGap, rawGap);
                                            rivalRunRawCycleMaximumGap = Mathf.Max(rivalRunRawCycleMaximumGap, rawGap);
                                        }
                                        rig.transform.localPosition = rivalBodyPosition;
                                        rig.transform.localRotation = rivalBodyRotation;
                                        rig.transform.localScale = rivalBodyScale;
                                        float gap = Mathf.Min(left.position.y - transform.position.y - rivalIdleLeftAnkle,
                                            right.position.y - transform.position.y - rivalIdleRightAnkle);
                                        minGap = Mathf.Min(minGap, gap);
                                        float lead = Vector3.Dot(left.position - right.position, transform.forward);
                                        if (lead > maxLead) { maxLead = lead; leadPhase = phase; }
                                        if (jogging)
                                        {
                                            rivalRunCycleMinimumGap = minGap;
                                            rivalRunCycleMaximumGap = Mathf.Max(rivalRunCycleMaximumGap, gap);
                                            rivalRunCalibrationSamples++;
                                        }
                                        if (sampleSpine)
                                        {
                                            Vector3 pivot = spine.position;
                                            lower += pivot - hips.position;
                                            upper += head.position - pivot;
                                        }
                                        // At most four native pose samples per loading frame.
                                        if ((sample & 3) == 3) yield return null;
                                    }
                                    if (float.IsNaN(minGap) || float.IsInfinity(minGap)) break;
                                    float pitch = sampleSpine ? SpinePitch(lower / samples, upper / samples, transform.forward)
                                        : RivalIdleSpinePitch;
                                    if (port == 3)
                                    {
                                        RivalSprintSpinePitch = pitch;
                                        RivalSprintGroundOffset = Mathf.Clamp(minGap, -.15f, .45f);
                                        RivalSprintPhaseOffset = leadPhase - jogLeadPhase;
                                        RivalSprint = pendingSprint;
                                    }
                                    else if (port == 2)
                                    {
                                        RivalWalkSpinePitch = pitch;
                                        RivalWalkGroundOffset = Mathf.Clamp(minGap, -.15f, .45f);
                                        RivalWalkPhaseOffset = leadPhase - jogLeadPhase;
                                        RivalWalk = pendingWalk;
                                    }
                                    else
                                    {
                                        RivalJogSpinePitch = pitch;
                                        rivalRunGroundOffset = Mathf.Clamp(minGap, -.15f, .45f);
                                        jogLeadPhase = leadPhase;
                                    }
                                }
                            }
                            finally
                            {
                                for (int port = 2; port < inputs; port++) fitMixer.SetInputWeight(port, 0f);
                                fitMixer.SetInputWeight(0, 1f); fitMixer.SetInputWeight(1, 0f);
                                idlePose.SetTime(.01d);
                                warmup.Evaluate(.001f);
                                rig.transform.localPosition = rivalBodyPosition;
                                rig.transform.localRotation = rivalBodyRotation;
                                rig.transform.localScale = rivalBodyScale;
                            }
                        }
                    }
                    // Fit existing equipped headgear to the restored native idle
                    // pose once, before this rig joins the passive pool.
                    yield return null;
#if UNITY_ANDROID && !UNITY_EDITOR
                    while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, due: true)) yield return null;
#endif
                    FitRivalHeadgear(animator, renderers);
                }
                finally
                {
                    if (warmup.IsValid()) warmup.Destroy();
                }
                animator.cullingMode = AnimatorCullingMode.CullCompletely;
                rig.SetActive(false);
                for (int i = 0; i < renderers.Length; i++)
                    if (renderers[i] != null) renderers[i].forceRenderingOff = authoredVisibility[i];
                // Allow disabled import colliders to finish their loading-time
                // teardown before applying the passive-rig reuse contract.
                yield return null;
                if (RecycleRetiredRivalRig(rig)) rig = null;
                prepared = true;
            }
            finally
            {
                if (warmup.IsValid()) warmup.Destroy();
                // A cancelled iterator or a rejected passive-pool admission
                // must not retain a second full rig under a live director.
                if (rig != null)
                {
                    rig.SetActive(false);
#if UNITY_ANDROID && !UNITY_EDITOR
                    AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                    Destroy(rig);
                }
                if (!prepared)
                {
                    RivalWalk = RivalSprint = null;
                    rivalBodyFitReady = false; rivalRunGroundOffset = 0f;
                    rivalRunCalibrationSamples = 0;
                    rivalRunCycleMinimumGap = rivalRunCycleMaximumGap = 0f;
                }
            }
        }

        internal bool TryRivalWeaponLayout(AarisWeaponSpec spec, out RivalWeaponLayout layout)
        {
            layout = null;
            return rivalWeaponLayoutsReady && spec != null &&
                rivalWeaponLayouts.TryGetValue(spec.id, out layout);
        }
        internal int RivalWeaponPartCapacity => rivalWeaponLayoutsReady ? rivalWeaponPartCapacity : 0;

        // The avatar can put the head behind the pelvis even in a forward jog.
        // Rotate about the lumbar joint, leaving the hips and both leg chains
        // untouched. Solve for a modest forward pitch of the hip-to-head line.
        // The existing speed-dependent lean is still added by the visual root.
        private static float SpinePitch(Vector3 lower, Vector3 upper, Vector3 forward)
        {
            const float target = 5f * Mathf.Deg2Rad;
            float z = Vector3.Dot(upper, forward);
            float reach = Mathf.Sqrt(z * z + upper.y * upper.y);
            if (reach < .1f || upper.y <= 0f) return 0f;
            float offset = lower.y * Mathf.Sin(target) - Vector3.Dot(lower, forward) * Mathf.Cos(target);
            float pitch = target - Mathf.Atan2(z, upper.y) + Mathf.Asin(Mathf.Clamp(offset / reach, -1f, 1f));
            return Mathf.Clamp(pitch * Mathf.Rad2Deg, 0f, 30f);
        }

        internal void FitAnimatedRivalBody(Transform model, Animator animator, Renderer[] renderers)
        {
            if (model == null || animator == null || !animator.isHuman) return;
            Transform helper = model.Find("Icosphere");
            if (helper != null) helper.gameObject.SetActive(false);
            if (rivalBodyFitReady)
            {
                model.localScale = rivalBodyScale; model.localPosition = rivalBodyPosition;
                model.localRotation = rivalBodyRotation;
                FitRivalSkinCulling(model, renderers); return;
            }
            // Bind-pose bounds include imported helper geometry. Even an
            // evaluated local AABB can have empty corners below the real sole
            // after a skin's transform rotates it into world space. Fit the
            // actual idle vertices once while loading; later rigs reuse it.
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            Transform spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Quaternion nativeSpine = Quaternion.identity;
            bool fitSpine = hips != null && spine != null && head != null;
            if (fitSpine)
            {
                Transform actor = model.parent;
                RivalIdleSpinePitch = SpinePitch(spine.position - hips.position, head.position - spine.position, actor.forward);
                RivalJogSpinePitch = RivalIdleSpinePitch;
                nativeSpine = spine.localRotation;
                spine.rotation = Quaternion.AngleAxis(RivalIdleSpinePitch, actor.right) * spine.rotation;
            }
            var baked = new Mesh();
            var vertices = new List<Vector3>(16384);
            Transform leftThigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform leftShin = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform leftBoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform rightThigh = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform rightShin = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            Transform rightBoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            bool measureLegs = leftThigh != null && leftShin != null && leftBoot != null &&
                rightThigh != null && rightShin != null && rightBoot != null;
            Vector3 leftHipPoint = measureLegs ? leftThigh.position : default;
            Vector3 leftKneePoint = measureLegs ? leftShin.position : default;
            Vector3 leftBootPoint = measureLegs ? leftBoot.position : default;
            Vector3 rightHipPoint = measureLegs ? rightThigh.position : default;
            Vector3 rightKneePoint = measureLegs ? rightShin.position : default;
            Vector3 rightBootPoint = measureLegs ? rightBoot.position : default;
            float legTop = Mathf.Max(leftHipPoint.y, rightHipPoint.y);
            float legSurfaceRadiusSquared = 0f;
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            foreach (Renderer renderer in renderers)
            {
                if (!(renderer is SkinnedMeshRenderer skin) || skin.sharedMesh == null || !skin.enabled) continue;
                // Compensate the baked scale so the cached world matrix
                // applies the renderer's transform exactly once.
                skin.BakeMesh(baked, true);
                baked.GetVertices(vertices);
                Matrix4x4 toWorld = skin.transform.localToWorldMatrix;
                for (int vertex = 0; vertex < vertices.Count; vertex++)
                {
                    Vector3 point = toWorld.MultiplyPoint3x4(vertices[vertex]);
                    float y = point.y;
                    low = Mathf.Min(low, y); high = Mathf.Max(high, y);
                    if (measureLegs && y <= legTop)
                    {
                        // Only the largest nearest-segment distance matters.
                        // Once one segment covers this vertex, no remaining
                        // segment can increase its minimum distance.
                        float distance = PointSegmentDistanceSquared(point, leftHipPoint, leftKneePoint);
                        if (distance <= legSurfaceRadiusSquared) continue;
                        distance = Mathf.Min(distance, PointSegmentDistanceSquared(point, leftKneePoint, leftBootPoint));
                        if (distance <= legSurfaceRadiusSquared) continue;
                        distance = Mathf.Min(distance, PointSegmentDistanceSquared(point, rightHipPoint, rightKneePoint));
                        if (distance <= legSurfaceRadiusSquared) continue;
                        distance = Mathf.Min(distance, PointSegmentDistanceSquared(point, rightKneePoint, rightBootPoint));
                        legSurfaceRadiusSquared = Mathf.Max(legSurfaceRadiusSquared, distance);
                    }
                }
            }
            if (fitSpine) spine.localRotation = nativeSpine;
            if (Application.isPlaying) Destroy(baked); else DestroyImmediate(baked);
            float height = high - low;
            // Imported Humanoid roots may be metres, centimetres, or already
            // incorrectly bind-fitted. Reject corrupt bounds, not the very
            // oversized rig this evaluated-pose calibration is meant to fix.
            if (float.IsNaN(height) || float.IsInfinity(height) || height < .05f || height > 100f) return;
            float scaleFactor = AarisOfflineRival.RivalBodyHeight / height;
            // Reuse this loading-time bake to measure cloth/boot thickness
            // around the two leg chains. A corpse's later IK changes those
            // chains, so its culling envelope needs their actual surface reach.
            RivalLegSurfaceRadius = measureLegs ? Mathf.Sqrt(legSurfaceRadiusSquared) * scaleFactor + .005f : 0f;
            float relativeLow = low - model.position.y;
            model.localScale *= scaleFactor;
            model.position += Vector3.up * (model.parent.position.y - model.position.y - relativeLow * scaleFactor);
            Transform left = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform right = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (left != null && right != null)
            {
                Vector3 anchor = (left.position + right.position) * .5f;
                Vector3 parent = model.parent.position;
                model.position += new Vector3(parent.x - anchor.x, 0f, parent.z - anchor.z);
            }
            rivalBodyScale = model.localScale; rivalBodyPosition = model.localPosition;
            rivalBodyRotation = model.localRotation; rivalBodyFitReady = true;
            rivalIdleLeftAnkle = left != null ? Mathf.Clamp(left.position.y - model.parent.position.y, .03f, .28f) : .075f;
            rivalIdleRightAnkle = right != null ? Mathf.Clamp(right.position.y - model.parent.position.y, .03f, .28f) : .075f;
            rivalIdleLeftSoleUp = left != null ? Quaternion.Inverse(left.rotation) * model.parent.up : Vector3.up;
            rivalIdleRightSoleUp = right != null ? Quaternion.Inverse(right.rotation) * model.parent.up : Vector3.up;
            FitRivalSkinCulling(model, renderers);
        }

        private static float PointSegmentDistanceSquared(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 segment = b - a;
            float length = segment.sqrMagnitude;
            float t = length > .000001f ? Mathf.Clamp01(Vector3.Dot(point - a, segment) / length) : 0f;
            return (point - (a + segment * t)).sqrMagnitude;
        }

        private static void FitRivalSkinCulling(Transform model, Renderer[] renderers)
        {
            // Root-space bounds must stay with the actor when the retargeted
            // jog moves the model origin down by ~25 cm. Keep the mesh's
            // actual skinning palette. Only the bounds reference changes.
            // Span both boots and the full arm swing. Allow pose motion up to
            // 4 cm below the fitted sole and 2 cm above the fitted crown.
            // These culling margins do not change the rig's fitted scale.
            // Local bounds follow yaw automatically.
            Transform actor = model.parent;
            float height = AarisOfflineRival.RivalBodyHeight;
            const float bootPoseMargin = .04f;
            const float crownPoseMargin = .02f;
            float soleOffset = actor.TryGetComponent(out CharacterController controller) ? controller.skinWidth : .05f;
            Bounds envelope = new Bounds(Vector3.up * (height * .5f - soleOffset +
                (crownPoseMargin - bootPoseMargin) * .5f),
                new Vector3(1.65f, height + bootPoseMargin + crownPoseMargin, 1.9f));
            foreach (Renderer renderer in renderers)
            {
                if (!(renderer is SkinnedMeshRenderer skin)) continue;
                skin.rootBone = actor;
                skin.localBounds = envelope;
                skin.updateWhenOffscreen = false;
            }
        }

        internal bool TryRivalFootCalibration(out float leftClearance, out float rightClearance,
            out Vector3 leftSoleUp, out Vector3 rightSoleUp)
        {
            leftClearance = rivalIdleLeftAnkle; rightClearance = rivalIdleRightAnkle;
            leftSoleUp = rivalIdleLeftSoleUp; rightSoleUp = rivalIdleRightSoleUp;
            return rivalBodyFitReady;
        }

        internal void BindRivalContactFeet(int slot, Transform left, Transform right,
            float leftClearance = .075f, float rightClearance = .075f)
        {
            if (rivalPresentation != null) rivalPresentation.BindFeet(slot, left, right, leftClearance, rightClearance);
        }
    }

    internal sealed partial class AarisOfflineRival
    {
        internal static void FitRivalTemplate(Transform model, Animator animator) => TryFitHumanoidModel(model, animator);
        private Transform rivalHeldWeapon, rivalTriggerGrip, rivalSupportGrip;
        private AarisOfflineBRDirector.RivalWeaponLayout rivalWeaponLayout;
        private AarisWeaponSpec rivalShownWeapon;
        private Vector3 rivalMuzzleLocal;
        private Transform rivalHips, rivalSpine, rivalChest;
        private Transform rivalLeftArm, rivalLeftForearm, rivalLeftHand, rivalLeftMiddle, rivalLeftThumb;
        private Transform rivalRightArm, rivalRightForearm, rivalRightHand;
        private Transform rivalLeftThigh, rivalLeftShin, rivalLeftFoot, rivalRightThigh, rivalRightShin, rivalRightFoot;
        private Vector3 rivalVisualRestPosition, rivalVisualRestScale;
        private Quaternion rivalVisualRestRotation;
        private float rivalStrideMetres = 2.15f, rivalRunSeconds = 1f, rivalTravelPhase;
        private AnimationClipPlayable walkPlayable, sprintPlayable;
        private float rivalWalkSeconds, rivalWalkShare, rivalJogStrideMetres, appliedMoveBlend;
        private float rivalSprintSeconds, rivalSprintShare;
        private float rivalActualSpeed, rivalPoseWarp, rivalPoseWarpVelocity, rivalLean, rivalGroundVisualOffset;
        private float rivalSlowSupportDrop;
        private Vector3 rivalActualVelocity;
        private bool rivalMotionSampled, rivalPoseReady, rivalBackpedalling;
        private struct RivalProceduralBone
        {
            internal Transform bone;
            internal Quaternion nativeRotation, completedRotation;
        }
        // Allocated with the roster slot. At most fifteen transforms are touched:
        // spine, chest, head, six arm/hand bones and six leg/foot bones. Native animation
        // need not key every idle channel, so it cannot undo our pose for us.
        // Most distant seats have no rig. Keep state per actor, but only
        // allocate pose storage once a visual actually binds to this actor.
        private RivalProceduralBone[] rivalProceduralBones;
        private int rivalProceduralBoneCount;
        private bool rivalProceduralApplied, rivalCompletedPoseAvailable;
        private Vector3 rivalCompletedRootPosition;
        private Quaternion rivalCompletedRootRotation;
        private const float RivalStandingHeight = 1.8f, RivalCrouchDrop = .40f;
        private float rivalCrouchAmount, rivalCrouchPose, rivalCrouchUntil, rivalNextCrouchAt;
        private float rivalNextStanceShapeAt, rivalLastStanceShapeAt;
        private Collider[] rivalStandHits;
        private float RivalShotHeight => 1.28f - RivalCrouchDrop * rivalCrouchAmount;
#if UNITY_EDITOR
        // Native QA observes the completed production pose rather than
        // sampling EditorApplication.update between animation and LateUpdate.
        private int rivalPoseAppliedFrame = -1;
        private Vector3 rivalPoseRawRootPosition, rivalPoseFittedRootPosition;
        private Vector3 rivalPosePreStanceLeftFoot, rivalPosePreStanceRightFoot;
        private float rivalPoseRawFootGap, rivalPoseFittedFootGap;
#endif
        private float rivalHitVisualAt = -10f, rivalNextFootProbe;
        private Vector3 rivalSupportPoint, rivalSupportNormal = Vector3.up;
        private bool rivalSupportValid;
        private float rivalLeftAnkleClearance, rivalRightAnkleClearance;
        private Vector3 rivalLeftSoleUp, rivalRightSoleUp;
        private Vector3 rivalLeftPlant, rivalRightPlant;
        private bool rivalLeftPlantLocked, rivalRightPlantLocked;
        // The main-thread foot queue drains one synchronous query at a time.
        // Consume all hits before the next actor. No actor retains this array.
        private static readonly RaycastHit[] rivalFootHits = new RaycastHit[12];
        private bool rivalDeathFalling, rivalDeathPoseVisible, rivalDeathPoseSettled;
        private AarisRivalCorpsePresentation rivalCorpsePresentation;
        private float rivalDeathAt;
        private Vector3 vehicleFallOffset;

        // The actor and loot stay at the confirmed kill. Only the falling rig
        // carries momentum. Stop short of walls and unsupported ledges.
        private Vector3 VehicleFallOffset()
        {
            if (strikeUntil <= Time.time || strikeVelocity.sqrMagnitude < .01f) return Vector3.zero;
            Vector3 direction = strikeVelocity.normalized;
            float distance = Mathf.Min(2.4f, strikeVelocity.magnitude * strikeRemaining * .5f);
            Vector3 origin = rivalDeathGround + Vector3.up * .55f;
            if (Physics.SphereCast(origin, .28f, direction, out RaycastHit obstacle,
                distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                distance = Mathf.Max(0f, obstacle.distance - .18f);
            Vector3 destination = origin + direction * distance;
            if (!Physics.Raycast(destination, Vector3.down, out RaycastHit floor, 1f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                floor.normal.y < .8f || Mathf.Abs(floor.point.y - RivalDeathFloorY(destination)) > .09f)
                return Vector3.zero;
            return direction * distance;
        }
        private Vector3 rivalDeathPivot, rivalDeathPivotInVisual, rivalDeathGround;
        private Quaternion rivalDeathVisualRotation, rivalDeathWeaponRotation;
        private Vector3 rivalDeathWeaponOffset;
        private Quaternion rivalDeathLeftThigh, rivalDeathLeftShin, rivalDeathLeftFoot;
        private Quaternion rivalDeathRightThigh, rivalDeathRightShin, rivalDeathRightFoot;
        private float rivalDeathLeftReach, rivalDeathRightReach;
        private Bounds rivalDeathInitialBounds;
        private Matrix4x4 rivalDeathActorToVisual;
        private bool rivalDeathBoundsReady;

        private void PrepareRivalHeldWeaponSlot()
        {
            if (rivalCorpsePresentation == null)
            {
                rivalCorpsePresentation = gameObject.AddComponent<AarisRivalCorpsePresentation>();
                rivalCorpsePresentation.Bind(this);
            }
            if (rivalHeldWeapon != null || owner == null || owner.RivalWeaponPartCapacity <= 0) return;
            var root = new GameObject("Rival held weapon"); root.transform.SetParent(transform, false);
            rivalHeldWeapon = root.transform;
            root.layer = hitReceiver != null && hitReceiver.QueryCollider != null
                ? hitReceiver.QueryCollider.gameObject.layer : gameObject.layer;
            rivalTriggerGrip = new GameObject("Trigger grip").transform; rivalTriggerGrip.SetParent(root.transform, false);
            rivalTriggerGrip.localPosition = new Vector3(.015f, -.045f, -.045f);
            rivalSupportGrip = new GameObject("Support grip").transform; rivalSupportGrip.SetParent(root.transform, false);
            root.SetActive(false);
        }

        private void CacheRivalPoseBones()
        {
            rivalPoseReady = false;
            if (detailedAnimator == null || !detailedAnimator.isHuman || visualRoot == null) return;
            rivalHips = detailedAnimator.GetBoneTransform(HumanBodyBones.Hips);
            rivalHead = detailedAnimator.GetBoneTransform(HumanBodyBones.Head);
            rivalHelmetRenderLayer = hitReceiver != null && hitReceiver.QueryCollider != null
                ? hitReceiver.QueryCollider.gameObject.layer : gameObject.layer;
            rivalSpine = detailedAnimator.GetBoneTransform(HumanBodyBones.Spine);
            rivalChest = detailedAnimator.GetBoneTransform(HumanBodyBones.Chest);
            if (rivalChest == null) rivalChest = rivalSpine;
            rivalLeftArm = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            rivalLeftForearm = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            rivalLeftHand = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftHand);
            rivalLeftMiddle = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
            rivalLeftThumb = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftThumbProximal);
            rivalRightArm = detailedAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            rivalRightForearm = detailedAnimator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            rivalRightHand = detailedAnimator.GetBoneTransform(HumanBodyBones.RightHand);
            rivalLeftThigh = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            rivalLeftShin = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            rivalLeftFoot = detailedAnimator.GetBoneTransform(HumanBodyBones.LeftFoot);
            rivalRightThigh = detailedAnimator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            rivalRightShin = detailedAnimator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            rivalRightFoot = detailedAnimator.GetBoneTransform(HumanBodyBones.RightFoot);
            rivalPoseReady = rivalHips != null && rivalChest != null && rivalLeftArm != null && rivalLeftForearm != null &&
                rivalLeftHand != null && rivalRightArm != null && rivalRightForearm != null && rivalRightHand != null;
            rivalVisualRestPosition = visualRoot.transform.localPosition;
            rivalVisualRestScale = visualRoot.transform.localScale;
            rivalVisualRestRotation = visualRoot.transform.localRotation;
            rivalGroundVisualOffset = capsule != null ? capsule.skinWidth : 0f;
            rivalSlowSupportDrop = 0f;
            CacheRivalProceduralBones();
            // Admission may happen mid-stride. Always take contact anatomy
            // from the one idle-pose calibration, never from a lifted run foot.
            if (owner == null || !owner.TryRivalFootCalibration(out rivalLeftAnkleClearance,
                out rivalRightAnkleClearance, out rivalLeftSoleUp, out rivalRightSoleUp))
            {
                rivalLeftAnkleClearance = rivalRightAnkleClearance = .075f;
                rivalLeftSoleUp = rivalLeftFoot != null ? Quaternion.Inverse(rivalLeftFoot.rotation) * Vector3.up : Vector3.up;
                rivalRightSoleUp = rivalRightFoot != null ? Quaternion.Inverse(rivalRightFoot.rotation) * Vector3.up : Vector3.up;
            }
            rivalLeftPlantLocked = rivalRightPlantLocked = false;
            rivalNextFootProbe = Time.time + (spatialSlot % 7) * .016f;
            if (owner != null) owner.BindRivalContactFeet(spatialSlot, rivalLeftFoot, rivalRightFoot,
                rivalLeftAnkleClearance, rivalRightAnkleClearance);
        }

        private void CacheRivalProceduralBones()
        {
            rivalProceduralBones ??= new RivalProceduralBone[15];
            rivalProceduralBoneCount = 0;
            rivalProceduralApplied = rivalCompletedPoseAvailable = false;
            if (rivalSpine != null && rivalSpine != rivalChest) CacheRivalProceduralBone(rivalSpine);
            CacheRivalProceduralBone(rivalChest);
            if (rivalHead != null) CacheRivalProceduralBone(rivalHead);
            CacheRivalProceduralBone(rivalLeftArm); CacheRivalProceduralBone(rivalLeftForearm); CacheRivalProceduralBone(rivalLeftHand);
            CacheRivalProceduralBone(rivalRightArm); CacheRivalProceduralBone(rivalRightForearm); CacheRivalProceduralBone(rivalRightHand);
            CacheRivalProceduralBone(rivalLeftThigh); CacheRivalProceduralBone(rivalLeftShin); CacheRivalProceduralBone(rivalLeftFoot);
            CacheRivalProceduralBone(rivalRightThigh); CacheRivalProceduralBone(rivalRightShin); CacheRivalProceduralBone(rivalRightFoot);
        }

        private void CacheRivalProceduralBone(Transform bone)
        {
            if (bone == null) return;
            rivalProceduralBones[rivalProceduralBoneCount++] = new RivalProceduralBone { bone = bone };
        }

        // Only the idle fit owns stature. Re-enabling a Humanoid or sampling
        // an imported root track can write its original scale. Repair drift
        // before pose solving without multiplying or resizing the hit capsule.
        private void RestoreRivalBodyScale(Transform model)
        {
            if (!model.localScale.Equals(rivalVisualRestScale))
                model.localScale = rivalVisualRestScale;
        }

        private void RestoreRivalNativePose()
        {
            if (!rivalProceduralApplied || rivalDeathFalling || Time.timeScale <= 0f) return;
            // Update runs before the normal animation phase. Restore only our
            // previous mutations; the graph remains free to write its next pose
            // at its existing cadence, including channels it leaves unchanged.
            for (int i = 0; i < rivalProceduralBoneCount; i++)
            {
                ref RivalProceduralBone pose = ref rivalProceduralBones[i];
                if (pose.bone != null) pose.bone.localRotation = pose.nativeRotation;
            }
            // Native Humanoid foot IK must evaluate from the fitted authored
            // root, just as loading calibration does. Feeding last frame's
            // crouch drop/lean back into its world-space foot stabilization
            // makes the next stance preserve an already elevated foot target.
            // Restore the entire procedural input before native evaluation;
            // LateUpdate applies this frame's visual offsets once afterwards.
            if (visualRoot != null)
            {
                visualRoot.transform.localPosition = rivalVisualRestPosition;
                visualRoot.transform.localRotation = rivalVisualRestRotation;
            }
            rivalProceduralApplied = false;
        }

        private void CaptureRivalNativePose()
        {
            for (int i = 0; i < rivalProceduralBoneCount; i++)
            {
                ref RivalProceduralBone pose = ref rivalProceduralBones[i];
                if (pose.bone != null) pose.nativeRotation = pose.bone.localRotation;
            }
        }

        private void CaptureRivalCompletedPose()
        {
            for (int i = 0; i < rivalProceduralBoneCount; i++)
            {
                ref RivalProceduralBone pose = ref rivalProceduralBones[i];
                if (pose.bone != null) pose.completedRotation = pose.bone.localRotation;
            }
            rivalCompletedRootPosition = visualRoot.transform.localPosition;
            rivalCompletedRootRotation = visualRoot.transform.localRotation;
            rivalProceduralApplied = rivalCompletedPoseAvailable = true;
        }

        private void RestoreRivalCompletedPose()
        {
            if (rivalProceduralApplied || !rivalCompletedPoseAvailable) return;
            // A pause or shot may occur after Update restored native input.
            // Restore the completed procedural rotations and visual root;
            // untouched native channels retain their latest evaluated pose.
            for (int i = 0; i < rivalProceduralBoneCount; i++)
            {
                ref RivalProceduralBone pose = ref rivalProceduralBones[i];
                if (pose.bone != null) pose.bone.localRotation = pose.completedRotation;
            }
            visualRoot.transform.localPosition = rivalCompletedRootPosition;
            visualRoot.transform.localRotation = rivalCompletedRootRotation;
            rivalProceduralApplied = true;
        }

        private void ConfigureRivalStride(AnimationClip run)
        {
            rivalRunSeconds = Mathf.Max(.1f, run.length);
            // Imported root-motion speed is the asset's stride calibration.
            // In-place clips retain a human-scale fallback; the playback phase
            // is always measured travel, including lateral movement and stops.
            Vector3 nativeSpeed = run.averageSpeed; nativeSpeed.y = 0f;
            float metresPerSecond = nativeSpeed.magnitude;
            rivalJogStrideMetres = owner != null && owner.RivalUsesNaturalJog ? 2.55f :
                metresPerSecond > .5f && metresPerSecond < 9f
                    ? Mathf.Clamp(metresPerSecond * rivalRunSeconds, 1.2f, 3.6f)
                    : Mathf.Clamp((owner != null ? owner.RivalJogSpeed : 4.2f) * rivalRunSeconds, 1.2f, 3.6f);
            // One solver owns foot support. Native Humanoid foot stabilization
            // retains world-space goals from the previous procedural crouch;
            // feeding those goals back into our stance IK lifts both feet.
            // Loading calibration uses this same unmodified native clip pose.
            if (detailedAnimator != null) detailedAnimator.stabilizeFeet = false;
            runPlayable.SetApplyFootIK(false);
            ((AnimationClipPlayable)animations.GetInput(0)).SetApplyFootIK(false);
            rivalTravelPhase = Mathf.Repeat(spatialSlot * .381966f, 1f);
            runPlayable.SetSpeed(0d);
            runPlaybackSpeed = 0f;
        }

        // The same distance clock drives all clips. Match the player's
        // 1.25 m walk, 2.55 m jog and 3.65 m sprint cycles at their endpoints.
        private void ApplyRivalGait(float speed, float dt, bool snap)
        {
            float walk = 0f;
            if (rivalWalkSeconds > 0f)
            {
                float target = 1f - Mathf.InverseLerp(2f, 3.8f, speed);
                walk = snap ? target : Mathf.MoveTowards(rivalWalkShare, target, dt * 7f);
            }
            float sprint = 0f;
            if (rivalSprintSeconds > 0f)
            {
                float target = Mathf.InverseLerp(owner.RivalJogSpeed, owner.RivalArmedSprintSpeed, speed);
                sprint = snap ? target : Mathf.MoveTowards(rivalSprintShare, target, dt * 7f);
                sprint = Mathf.Min(sprint, 1f - walk);
            }
            if (!snap && appliedMoveBlend == visualBlend && rivalWalkShare == walk &&
                rivalSprintShare == sprint) return;
            appliedMoveBlend = visualBlend;
            rivalWalkShare = walk;
            rivalSprintShare = sprint;
            float jog = 1f - walk - sprint;
            rivalStrideMetres = rivalJogStrideMetres * jog + 1.25f * walk + 3.65f * sprint;
            animations.SetInputWeight(0, 1f - visualBlend);
            animations.SetInputWeight(1, visualBlend * jog);
            if (rivalWalkSeconds > 0f) animations.SetInputWeight(2, visualBlend * walk);
            if (rivalSprintSeconds > 0f) animations.SetInputWeight(3, visualBlend * sprint);
        }

        private void TickRivalLocomotion(Vector3 actualTravel, float dt)
        {
            actualTravel.y = 0f;
            rivalMotionSampled = true;
            float distance = actualTravel.magnitude;
            float inverseTime = dt > .00001f ? 1f / dt : 0f;
            rivalActualVelocity = actualTravel * inverseTime;
            rivalActualSpeed = distance * inverseTime;
            if (!hasAnimations || !runPlayable.IsValid()) return;
            ApplyRivalGait(rivalActualSpeed, dt, false);
            // A fast pivot should not reverse the clip for one frame. Only
            // slower steps need a facing query. Use separate entry and exit
            // angles so an oblique backstep cannot alternate every frame.
            if (rivalActualSpeed < .06f || rivalActualSpeed >= owner.RivalJogSpeed * .9f)
                rivalBackpedalling = false;
            else
            {
                float forward = Vector3.Dot(rivalActualVelocity, transform.forward);
                if (forward > -.42f * rivalActualSpeed) rivalBackpedalling = false;
                else if (forward < -.65f * rivalActualSpeed) rivalBackpedalling = true;
            }
            if (actualTravel.sqrMagnitude > .0000001f)
            {
                // Preserve the slow-step fallback on avatars without a walk.
                float stride = rivalWalkSeconds <= 0f && canSee && rivalActualSpeed < 1.4f
                    ? Mathf.Lerp(1.25f, rivalStrideMetres, rivalActualSpeed / 1.4f)
                    : rivalStrideMetres;
                rivalTravelPhase = Mathf.Repeat(rivalTravelPhase +
                    (rivalBackpedalling ? -distance : distance) / stride, 1f);
            }
            SampleRivalGait();
        }

        private void SampleRivalGait()
        {
            runPlayable.SetTime(rivalTravelPhase * rivalRunSeconds);
            if (rivalWalkSeconds > 0f && rivalWalkShare > 0f && visualBlend > 0f)
                walkPlayable.SetTime(Mathf.Repeat(rivalTravelPhase + owner.RivalWalkPhaseOffset, 1f) * rivalWalkSeconds);
            if (rivalSprintSeconds > 0f && rivalSprintShare > 0f && visualBlend > 0f)
                sprintPlayable.SetTime(Mathf.Repeat(rivalTravelPhase + owner.RivalSprintPhaseOffset, 1f) * rivalSprintSeconds);
        }

        private bool BeginRivalCombatCrouch(float now)
        {
            if (now < rivalNextCrouchAt || virtualBody || !rivalPoseReady ||
                rivalLeftFoot == null || rivalRightFoot == null || capsule == null ||
                !capsule.enabled || !capsule.isGrounded || groundWindowVaultActive) return false;
            rivalCrouchUntil = now + 1.35f;
            rivalNextCrouchAt = now + 5.7f + (Mathf.Max(0, spatialSlot) % 4) * .37f;
            return true;
        }

        private void ResetRivalCombatStance()
        {
            rivalCrouchAmount = rivalCrouchPose = rivalCrouchUntil = 0f;
            // Called only after unregistering a newly virtualized native body.
            // The distant proxy and conservative logical sweep are standing.
            if (capsule != null && !capsule.enabled && Mathf.Abs(capsule.height - RivalStandingHeight) > .001f)
            {
                capsule.height = RivalStandingHeight;
                capsule.center = new Vector3(0f, RivalStandingHeight * .5f, 0f);
            }
        }

        private bool RivalStandVolumeClear(float height)
        {
            float radius = Mathf.Max(.05f, capsule.radius - .02f);
            Vector3 bottom = transform.TransformPoint(capsule.center) - Vector3.up * (capsule.height * .5f);
            Vector3 from = bottom + Vector3.up * Mathf.Max(radius, capsule.height - radius);
            Vector3 to = bottom + Vector3.up * Mathf.Max(radius, height - radius);
            rivalStandHits ??= new Collider[8];
            int count = Physics.OverlapCapsuleNonAlloc(from, to, radius, rivalStandHits,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count >= rivalStandHits.Length) return false;
            for (int i = 0; i < count; i++)
            {
                Collider obstacle = rivalStandHits[i];
                if (obstacle != null && !obstacle.transform.IsChildOf(transform)) return false;
            }
            return true;
        }

        private void UpdateRivalCombatStance(float now, float dt, bool requested)
        {
            // Only the already-admitted native body changes stance. Shapes
            // are reused and changed at most 30Hz during a transition; stable
            // standing/crouching does no native geometry work or overlap query.
            if (capsule == null) { rivalCrouchAmount = rivalCrouchPose = 0f; return; }
            if (now < rivalNextStanceShapeAt || dt <= 0f) return;
            float elapsed = Mathf.Clamp(now - rivalLastStanceShapeAt, 0f, .1f);
            rivalNextStanceShapeAt = now + 1f / 30f;
            rivalLastStanceShapeAt = now;
            requested &= !virtualBody && rivalPoseReady && capsule.enabled &&
                capsule.isGrounded && !groundWindowVaultActive && horizontalVelocity.sqrMagnitude < .65f * .65f;
            float amount = Mathf.MoveTowards(rivalCrouchAmount, requested ? 1f : 0f, elapsed * 4f);
            if (Mathf.Abs(amount - rivalCrouchAmount) < .0001f) return;
            float height = RivalStandingHeight - RivalCrouchDrop * amount;
            if (height > capsule.height + .001f && capsule.enabled && !RivalStandVolumeClear(height))
            {
                rivalNextStanceShapeAt = now + .12f;
                return;
            }
            rivalCrouchAmount = amount;
            capsule.height = height;
            capsule.center = new Vector3(0f, height * .5f, 0f);
            // Publish changes to the current-pose query companion as well as
            // the movement CCT. No stale standing head hitbox survives a crouch.
            if (hitReceiver != null) hitReceiver.Publish();
        }

        private void ApplyRivalCombatStancePose(float dt)
        {
            rivalCrouchPose = Mathf.MoveTowards(rivalCrouchPose, rivalCrouchAmount, dt * 5f);
            if (rivalCrouchPose <= .0001f || rivalLeftFoot == null || rivalRightFoot == null) return;
            Vector3 left = rivalLeftFoot.position, right = rivalRightFoot.position;
#if UNITY_EDITOR
            rivalPosePreStanceLeftFoot = left;
            rivalPosePreStanceRightFoot = right;
#endif
            // Keep the original limb lengths and soles. Lower the pelvis into
            // a compact two-knee stance rather than shrinking the whole model
            // or rotating an upright body through the floor.
            // Humanoid idle evaluation does not necessarily rewrite a bone's
            // local translation. Apply the offset to the visual root, which
            // LateUpdate resets from its cached rest pose every frame, so a
            // held crouch cannot accumulate another pelvis drop each frame.
            visualRoot.transform.position -= (Vector3.up * RivalCrouchDrop + transform.forward * .055f) * rivalCrouchPose;
            rivalChest.rotation = Quaternion.AngleAxis(6f * rivalCrouchPose, transform.right) * rivalChest.rotation;
            SolveRivalLimb(rivalLeftThigh, rivalLeftShin, rivalLeftFoot, left, transform.forward);
            SolveRivalLimb(rivalRightThigh, rivalRightShin, rivalRightFoot, right, transform.forward);
        }

        private void LateUpdate()
        {
            if (rivalDeathFalling) return; // A prewarmed presentation-only component owns the corpse.
            bool visible = visualRoot != null && visualRoot.activeInHierarchy && !detailedRenderingSuppressed && IsAlive;
            if (!visible || !rivalPoseReady)
            {
                PublishRivalHeadQuery();
                if (rivalHeldWeapon != null && rivalHeldWeapon.gameObject.activeSelf) rivalHeldWeapon.gameObject.SetActive(false);
                return;
            }
            RestoreRivalBodyScale(visualRoot.transform);
            if (Time.timeScale <= 0f)
            {
                RestoreRivalCompletedPose();
                PublishRivalHeadQuery();
                DrawRivalHeldWeapon();
                DrawRivalHelmet();
                return;
            }
            CaptureRivalNativePose();
            float dt = Mathf.Min(Time.deltaTime, .1f);
            Vector3 localTravel = transform.InverseTransformDirection(rivalActualVelocity);
            if (rivalBackpedalling) localTravel = -localTravel;
            float yaw = rivalActualSpeed > .2f ? Mathf.Atan2(localTravel.x, Mathf.Abs(localTravel.z)) * Mathf.Rad2Deg : 0f;
            yaw = Mathf.Clamp(yaw, -55f, 55f);
            rivalPoseWarp = Mathf.SmoothDampAngle(rivalPoseWarp, yaw, ref rivalPoseWarpVelocity, .13f, 280f, dt);
            rivalLean = Mathf.Lerp(rivalLean, Mathf.InverseLerp(1.2f, 6f, rivalActualSpeed) * 5.5f, 1f - Mathf.Exp(-9f * dt));
#if UNITY_EDITOR
            rivalPoseRawRootPosition = visualRoot.transform.localPosition;
            rivalPoseRawFootGap = ReadRivalPoseFootGap();
#endif
            visualRoot.transform.localPosition = rivalVisualRestPosition;
            Quaternion travelRotation = Quaternion.Euler(rivalLean, rivalPoseWarp, 0f);
            visualRoot.transform.localRotation = travelRotation * rivalVisualRestRotation;
            if (rivalSpine != null && owner != null)
            {
                float movingPitch = Mathf.Lerp(owner.RivalJogSpinePitch, owner.RivalWalkSpinePitch, rivalWalkShare) +
                    (owner.RivalSprintSpinePitch - owner.RivalJogSpinePitch) * rivalSprintShare;
                float pitch = Mathf.Lerp(owner.RivalIdleSpinePitch, movingPitch, visualBlend);
                Vector3 axis = transform.rotation * (travelRotation * Vector3.right);
                rivalSpine.rotation = Quaternion.AngleAxis(pitch, axis) * rivalSpine.rotation;
                // The jog already keys a lowered gaze. Counter most of the
                // added lumbar pitch at the head without overriding its yaw.
                if (rivalHead != null && visualBlend > 0f)
                    rivalHead.rotation = Quaternion.AngleAxis(-.7f * pitch * visualBlend, axis) * rivalHead.rotation;
            }
            // The correction follows the actual mixer weight, so starting,
            // braking and cull/resume retain the same continuous pose. It is
            // a cached clip-origin fit, not a per-frame floor snap.
            if (owner != null)
            {
                float offset = Mathf.Lerp(owner.RivalRunGroundOffset, owner.RivalWalkGroundOffset, rivalWalkShare) +
                    (owner.RivalSprintGroundOffset - owner.RivalRunGroundOffset) * rivalSprintShare;
                visualRoot.transform.position -= Vector3.up * (offset * visualBlend);
            }
            ApplyRivalCombatStancePose(dt);
            // Lower body follows travel. Keep the torso and firearm towards
            // the threat, with bounded spinal twist rather than a snapped yaw.
            rivalChest.rotation = Quaternion.AngleAxis(-rivalPoseWarp * .8f, transform.up) * rivalChest.rotation;
            float hitAge = Time.time - rivalHitVisualAt;
            if (hitAge >= 0f && hitAge < .20f)
                rivalChest.rotation = Quaternion.AngleAxis(-7f * Mathf.Sin(hitAge / .20f * Mathf.PI), transform.right) * rivalChest.rotation;
            UpdateRivalFootContacts();
            UpdateRivalHeldPose();
            PublishRivalHeadQuery();
            DrawRivalHelmet();
            CaptureRivalCompletedPose();
#if UNITY_EDITOR
            rivalPoseAppliedFrame = Time.frameCount;
#endif
        }

        private void UpdateRivalHeldPose()
        {
            if (rivalHeldWeapon == null || owner == null || carriedGun == null || !rivalPoseReady ||
                !owner.TryRivalWeaponLayout(carriedGun, out AarisOfflineBRDirector.RivalWeaponLayout layout))
            {
                if (rivalHeldWeapon != null && rivalHeldWeapon.gameObject.activeSelf) rivalHeldWeapon.gameObject.SetActive(false);
                return;
            }
            if (rivalShownWeapon != carriedGun)
            {
                rivalShownWeapon = carriedGun;
                rivalWeaponLayout = layout;
                rivalMuzzleLocal = layout.muzzle;
            }
            if (!rivalHeldWeapon.gameObject.activeSelf) rivalHeldWeapon.gameObject.SetActive(true);
            Vector3 forward = transform.forward;
            Vector3 chest = rivalChest.position;
            if (canSee && target != null)
            {
                Vector3 aimPoint = targetCapsule != null ? target.TransformPoint(targetCapsule.center) :
                    target.position + Vector3.up * 1.07f;
                Vector3 toward = aimPoint - chest;
                if (toward.sqrMagnitude > .01f) forward = toward.normalized;
            }
            float movingLower = canSee ? 0f : Mathf.InverseLerp(.4f, 5.5f, rivalActualSpeed);
            Quaternion aim = Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(12f * movingLower, 0f, 0f);
            Vector3 receiver = chest + aim * new Vector3(.10f, -.09f - .035f * movingLower, .14f);
            rivalHeldWeapon.SetPositionAndRotation(receiver, aim);
            float supportZ = carriedGun.category == "Pistol" ? -.025f : Mathf.Clamp(carriedGun.presentationLengthMetres * .38f, .20f, .43f);
            Vector3 rightShoulder = rivalRightArm.position, leftShoulder = rivalLeftArm.position;
            float rightReach = GripReach(rightShoulder, rivalRightForearm.position, rivalRightHand.position);
            float leftReach = GripReach(leftShoulder, rivalLeftForearm.position, rivalLeftHand.position);
            FitRivalGrips(rivalHeldWeapon, rivalTriggerGrip, rivalSupportGrip, supportZ,
                rightShoulder, rightReach, leftShoulder, leftReach);
            Vector3 trigger = rivalTriggerGrip.position, support = rivalSupportGrip.position;
            Vector3 right = transform.right;
            Vector3 rightHint = right * .35f - Vector3.up, leftHint = -right * .3f - Vector3.up;
            SolveRivalLimb(rivalRightArm, rivalRightForearm, rivalRightHand, trigger, rightHint);
            SolveRivalLimb(rivalLeftArm, rivalLeftForearm, rivalLeftHand, support, leftHint);
            if ((rivalRightHand.position - trigger).sqrMagnitude > .000004f)
                SolveRivalLimb(rivalRightArm, rivalRightForearm, rivalRightHand, trigger, rightHint);
            if ((rivalLeftHand.position - support).sqrMagnitude > .000004f)
                SolveRivalLimb(rivalLeftArm, rivalLeftForearm, rivalLeftHand, support, leftHint);
            rivalRightHand.rotation = Quaternion.Slerp(rivalRightHand.rotation,
                aim * Quaternion.Inverse(Quaternion.Euler(carriedGun.handRotation)), .88f);
            if (rivalLeftMiddle != null && rivalLeftThumb != null)
            {
                rivalLeftHand.GetPositionAndRotation(out Vector3 palm, out Quaternion hand);
                Vector3 finger = rivalLeftMiddle.position - palm;
                Vector3 thumb = Vector3.ProjectOnPlane(rivalLeftThumb.position - palm, finger);
                if (finger.sqrMagnitude > .0001f && thumb.sqrMagnitude > .0001f)
                {
                    Quaternion inverse = Quaternion.Inverse(Quaternion.LookRotation(finger, thumb));
                    Vector3 across = rivalHeldWeapon.right, barrel = rivalHeldWeapon.forward;
                    Quaternion a = Quaternion.LookRotation(across, barrel) * inverse * hand;
                    Quaternion b = Quaternion.LookRotation(-across, barrel) * inverse * hand;
                    rivalLeftHand.rotation = Quaternion.Angle(hand, a) < Quaternion.Angle(hand, b) ? a : b;
                }
            }
            DrawRivalHeldWeapon();
        }

        private static float GripReach(Vector3 shoulder, Vector3 elbow, Vector3 hand) =>
            Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, hand) - .025f;

        private static void FitRivalGrips(Transform weapon, Transform triggerGrip, Transform supportGrip,
            float supportZ, Vector3 rightShoulder, float rightReach, Vector3 leftShoulder, float leftReach)
        {
            Vector3 trigger = triggerGrip.position;
            Vector3 toTrigger = trigger - rightShoulder;
            float triggerDistance = toTrigger.magnitude;
            if (triggerDistance > rightReach)
            {
                weapon.position -= toTrigger.normalized * Mathf.Min(.18f, triggerDistance - rightReach);
                trigger = triggerGrip.position;
            }

            // Both markers are direct children. Test the sliding grip in weapon
            // space without publishing each rejected candidate to the hierarchy.
            Vector3 local = new Vector3(-.04f, -.035f, supportZ);
            Vector3 support = weapon.TransformPoint(local);
            for (int i = 0; i < 3 && local.z > .10f; i++)
            {
                if (Vector3.Distance(leftShoulder, support) <= leftReach) break;
                local.z -= .055f;
                support = weapon.TransformPoint(local);
            }
            if (!supportGrip.localPosition.Equals(local)) supportGrip.localPosition = local;

            // The remaining corrections are pure translations. The left arm
            // must see this iteration's right-arm correction before it moves.
            Vector3 shift = Vector3.zero;
            for (int fit = 0; fit < 3; fit++)
            {
                bool moved = FitRivalGripReach(rightShoulder, rightReach, trigger, ref shift);
                moved |= FitRivalGripReach(leftShoulder, leftReach, support, ref shift);
                if (!moved) break;
            }
            if (!shift.Equals(Vector3.zero)) weapon.position += shift;
        }

        private static bool FitRivalGripReach(Vector3 shoulder, float reach, Vector3 grip, ref Vector3 shift)
        {
            Vector3 delta = (grip + shift) - shoulder;
            float distance = delta.magnitude;
            if (!(distance > reach && distance > .001f)) return false;
            shift -= delta * ((distance - reach) / distance);
            return true;
        }

        private void DrawRivalHeldWeapon()
        {
            if (rivalWeaponLayout == null || rivalHeldWeapon == null || !rivalHeldWeapon.gameObject.activeInHierarchy) return;
            Matrix4x4 rootMatrix = rivalHeldWeapon.localToWorldMatrix;
            if (owner != null && owner.QueueRivalGear(rivalWeaponLayout, rootMatrix, rivalHeldWeapon.gameObject.layer))
                return;
            for (int part = 0; part < rivalWeaponLayout.meshes.Length; part++)
            {
                Mesh mesh = rivalWeaponLayout.meshes[part];
                Material[] materials = rivalWeaponLayout.materials[part];
                Matrix4x4 matrix = rootMatrix * rivalWeaponLayout.matrices[part];
                int count = Mathf.Min(mesh.subMeshCount, materials.Length);
                for (int submesh = 0; submesh < count; submesh++)
                {
                    if (materials[submesh] == null) continue;
                    // The full Humanoid casts the actor's silhouette. Tiny
                    // repeated firearm pieces need no extra shadow draw per
                    // submesh, especially across nearby Android encounters.
                    // Keep receiving world shadows on the visible gun.
                    Graphics.DrawMesh(mesh, matrix, materials[submesh], rivalHeldWeapon.gameObject.layer,
                        null, submesh, null, ShadowCastingMode.Off, true);
                }
            }
        }

        internal bool TryGetHeldGunMuzzle(out Vector3 muzzle)
        {
            muzzle = Vector3.zero;
            if (rivalHeldWeapon == null || !rivalHeldWeapon.gameObject.activeInHierarchy ||
                rivalShownWeapon == null || rivalShownWeapon != carriedGun) return false;
            muzzle = rivalHeldWeapon.TransformPoint(rivalMuzzleLocal);
            return true;
        }

        internal bool TryGetHeldGunEjectionPort(out Vector3 port)
        {
            port = Vector3.zero;
            if (rivalHeldWeapon == null || !rivalHeldWeapon.gameObject.activeInHierarchy ||
                rivalShownWeapon == null || rivalShownWeapon != carriedGun) return false;
            port = rivalHeldWeapon.TransformPoint(new Vector3(.045f, .01f, .08f));
            return true;
        }

        private static void SolveRivalLimb(Transform upper, Transform lower, Transform end, Vector3 goal, Vector3 bendHint)
        {
            if (upper == null || lower == null || end == null) return;
            Vector3 start = upper.position;
            Vector3 joint = lower.position;
            float a = Vector3.Distance(start, joint), b = Vector3.Distance(joint, end.position);
            Vector3 direction = goal - start; float rawDistance = direction.magnitude;
            if (a < .03f || b < .03f || rawDistance < .02f) return;
            direction /= rawDistance;
            float distance = Mathf.Clamp(rawDistance, Mathf.Abs(a - b) + .005f, a + b - .008f);
            float along = (a * a - b * b + distance * distance) / (2f * distance);
            Vector3 pole = Vector3.ProjectOnPlane(bendHint, direction);
            if (pole.sqrMagnitude < .00001f) pole = Vector3.ProjectOnPlane(joint - start, direction);
            if (pole.sqrMagnitude < .00001f) return;
            Vector3 bend = start + direction * along + pole.normalized * Mathf.Sqrt(Mathf.Max(0f, a * a - along * along));
            upper.rotation = Quaternion.FromToRotation(joint - start, bend - start) * upper.rotation;
            joint = lower.position;
            lower.rotation = Quaternion.FromToRotation(end.position - joint, start + direction * distance - joint) * lower.rotation;
        }

        private void UpdateRivalFootContacts()
        {
            if (rivalLeftFoot == null || rivalRightFoot == null || groundWindowVaultActive || capsule == null || !capsule.isGrounded)
            { rivalSupportValid = false; rivalLeftPlantLocked = rivalRightPlantLocked = false; rivalSlowSupportDrop = 0f; return; }
            if (Time.time >= rivalNextFootProbe && owner != null)
                owner.RequestRivalFootProbe(spatialSlot, this, Time.time);
            if (!rivalSupportValid || (transform.position - rivalSupportPoint).sqrMagnitude > 1.4f * 1.4f)
            {
                // A lost/saturated or outdated floor sample cannot preserve
                // world-space plants. The next valid plane must admit fresh
                // goals instead of pulling the ankles toward an old ledge.
                rivalSupportValid = rivalLeftPlantLocked = rivalRightPlantLocked = false;
                rivalSlowSupportDrop = 0f;
                // The capsule is grounded even if this frame's shared foot
                // probe budget is spent. Match the proxy's sole offset until
                // a fresh plane is available, without reusing stale IK goals.
                rivalGroundVisualOffset = capsule.skinWidth;
                visualRoot.transform.position -= Vector3.up * rivalGroundVisualOffset;
                return;
            }
            // CharacterController skinWidth leaves the actor origin above its
            // support plane. Keep the visible soles on that actual plane,
            // without moving the authoritative capsule or changing its height.
            float originGap = Vector3.Dot(transform.position - rivalSupportPoint, rivalSupportNormal) /
                Mathf.Max(.65f, rivalSupportNormal.y);
            float targetOffset = Mathf.Clamp(originGap, -.08f, .18f);
            rivalGroundVisualOffset = Mathf.Lerp(rivalGroundVisualOffset, targetOffset,
                1f - Mathf.Exp(-20f * Mathf.Min(Time.deltaTime, .1f)));
            visualRoot.transform.position -= Vector3.up * rivalGroundVisualOffset;
            // A slow grounded reposition has a support foot throughout its
            // cycle. A partially blended jog can lift both authored ankles a
            // few centimetres, so choose the lower measured foot for contact.
            // Keep the normal narrow admission for its swing foot and for runs.
            float leftGap = Vector3.Dot(rivalLeftFoot.position - rivalSupportPoint, rivalSupportNormal) - rivalLeftAnkleClearance;
            float rightGap = Vector3.Dot(rivalRightFoot.position - rivalSupportPoint, rivalSupportNormal) - rivalRightAnkleClearance;
            bool slowSupport = rivalActualSpeed > .05f && rivalActualSpeed <= 1.6f && rivalCrouchPose < .05f;
            bool leftSupports = leftGap <= rightGap;
            float requiredDrop = 0f;
            if (slowSupport)
                requiredDrop = leftSupports
                    ? RequiredRivalSupportDrop(rivalLeftThigh, rivalLeftShin, rivalLeftFoot, leftGap, rivalLeftPlantLocked, rivalLeftPlant)
                    : RequiredRivalSupportDrop(rivalRightThigh, rivalRightShin, rivalRightFoot, rightGap, rivalRightPlantLocked, rivalRightPlant);
            // The partially blended jog can put a slow support target just
            // beyond the unchanged leg length. Fit only that measured reach
            // deficit, never the full ankle gap. The actor/capsule does not
            // move. Release the small visual compression smoothly as the
            // support changes, the actor stops, crouches or resumes running.
            rivalSlowSupportDrop = Mathf.Max(requiredDrop,
                Mathf.MoveTowards(rivalSlowSupportDrop, requiredDrop, .3f * Mathf.Min(Time.deltaTime, .1f)));
            visualRoot.transform.position -= rivalSupportNormal * rivalSlowSupportDrop;
#if UNITY_EDITOR
            rivalPoseFittedRootPosition = visualRoot.transform.localPosition;
            rivalPoseFittedFootGap = ReadRivalPoseFootGap();
#endif
            PlantRivalFoot(rivalLeftThigh, rivalLeftShin, rivalLeftFoot, rivalLeftAnkleClearance, rivalLeftSoleUp,
                slowSupport && leftSupports, ref rivalLeftPlantLocked, ref rivalLeftPlant);
            PlantRivalFoot(rivalRightThigh, rivalRightShin, rivalRightFoot, rivalRightAnkleClearance, rivalRightSoleUp,
                slowSupport && !leftSupports, ref rivalRightPlantLocked, ref rivalRightPlant);
        }

        internal bool TryRefreshRivalFootSupport(float now)
        {
            // A queued actor can leave the camera, die, lose its rig or become
            // airborne before its turn. Inspect at most twelve stale slots in
            // one frame; never scan the full roster to find three valid feet.
            if (!isActiveAndEnabled || !IsAlive || owner == null || !owner.CanEngage ||
                now < rivalNextFootProbe || !rivalPoseReady || detailedRenderingSuppressed ||
                visualRoot == null || !visualRoot.activeInHierarchy || rivalLeftFoot == null || rivalRightFoot == null ||
                groundWindowVaultActive || capsule == null || !capsule.enabled || !capsule.isGrounded) return false;
            rivalNextFootProbe = now + .12f;
            int count = Physics.RaycastNonAlloc(transform.position + Vector3.up * .45f, Vector3.down,
                rivalFootHits, .85f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            rivalSupportValid = false;
            float nearest = float.PositiveInfinity;
            if (count < rivalFootHits.Length)
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = rivalFootHits[i]; Collider collider = hit.collider;
                    if (collider == null || collider is CharacterController || collider.transform.IsChildOf(transform) ||
                        AarisRivalHitReceiver.IsQueryReceiver(collider) || hit.normal.y < .65f || hit.distance >= nearest) continue;
                    nearest = hit.distance; rivalSupportPoint = hit.point; rivalSupportNormal = hit.normal; rivalSupportValid = true;
                }
            return true; // A saturated or empty ray still spent one query.
        }

        private float RequiredRivalSupportDrop(Transform thigh, Transform shin, Transform foot,
            float gap, bool locked, Vector3 plant)
        {
            if (thigh == null || shin == null || foot == null || gap > .14f) return 0f;
            Vector3 authored = foot.position;
            // Preserve an eligible world plant. Otherwise use the exact
            // projection that PlantRivalFoot will admit below. Lowering the
            // visual root along this support normal leaves that projection
            // unchanged, including on an inclined support plane.
            Vector3 goal = locked && gap <= .105f && (authored - plant).sqrMagnitude <= .21f * .21f
                ? plant : authored - rivalSupportNormal * gap;
            float reach = Vector3.Distance(thigh.position, shin.position) +
                Vector3.Distance(shin.position, authored) - .010f;
            Vector3 toHip = thigh.position - goal;
            float height = Vector3.Dot(toHip, rivalSupportNormal);
            float tangentSquared = Mathf.Max(0f, toHip.sqrMagnitude - height * height);
            if (reach <= 0f || height <= 0f || tangentSquared >= reach * reach) return 0f;
            float reachableHeight = Mathf.Sqrt(reach * reach - tangentSquared);
            // A six-centimetre ceiling is a small stance adjustment, not a
            // replacement for jumping, vaulting or an unreachable step. The
            // original contact solver still rejects every impossible reach.
            return Mathf.Clamp(height - reachableHeight, 0f, .06f);
        }

        private void PlantRivalFoot(Transform thigh, Transform shin, Transform foot, float clearance, Vector3 soleUp,
            bool requireSlowSupport, ref bool locked, ref Vector3 plant)
        {
            if (thigh == null || shin == null || foot == null) { locked = false; return; }
            Vector3 authored = foot.position;
            float gap = Vector3.Dot(authored - rivalSupportPoint, rivalSupportNormal) - clearance;
            if (locked && (gap > .105f || Vector3.Distance(authored, plant) > .21f)) locked = false;
            if (!locked && (gap < .045f || requireSlowSupport && gap < .14f))
            {
                plant = authored - rivalSupportNormal * gap; locked = true;
            }
            if (!locked) return;
            Vector3 delta = plant - authored;
            if (delta.sqrMagnitude > .22f * .22f) { locked = false; return; }
            float upper = Vector3.Distance(thigh.position, shin.position);
            float lower = Vector3.Distance(shin.position, foot.position);
            float requestedReach = Vector3.Distance(thigh.position, plant);
            // The analytic solver clamps impossible reaches. Such a clamp
            // is not a planted foot: retaining its lock drags the endpoint as
            // the hip moves. Release before solving and admit a later valid
            // stance goal instead of silently stretching/sliding the leg.
            if (requestedReach > upper + lower - .009f || requestedReach < Mathf.Abs(upper - lower) + .005f)
            { locked = false; return; }
            // Keep the knee in the plane of the turned lower body. The
            // capsule may face the camera target during a sideways step.
            Vector3 kneeAxis = Quaternion.AngleAxis(rivalPoseWarp, Vector3.up) * transform.forward;
            SolveRivalLimb(thigh, shin, foot, plant, kneeAxis);
            if ((foot.position - plant).sqrMagnitude > .0001f) { locked = false; return; }
            // Humanoid ankle bone axes vary by importer. The fitted idle
            // sole basis, rather than Transform.up, identifies the boot sole.
            Quaternion rotation = Quaternion.FromToRotation(foot.rotation * soleUp, rivalSupportNormal) * foot.rotation;
            // The native input pose is restored every Update. A fixed partial
            // blend restarts from that pose each frame, so it never converges
            // and leaves a crouched boot tilted through its support plane.
            // A locked sole owns its support orientation completely; its
            // authored swing rotation returns when the world plant releases.
            foot.rotation = rotation;
        }

#if UNITY_EDITOR
        private float ReadRivalPoseFootGap()
        {
            if (rivalLeftFoot == null || rivalRightFoot == null || !rivalSupportValid) return 0f;
            return Mathf.Min(Vector3.Dot(rivalLeftFoot.position - rivalSupportPoint, rivalSupportNormal) - rivalLeftAnkleClearance,
                Vector3.Dot(rivalRightFoot.position - rivalSupportPoint, rivalSupportNormal) - rivalRightAnkleClearance);
        }
#endif

        private void RecordRivalHitVisual() { rivalHitVisualAt = Time.time; }

        private bool BeginRivalDeathPresentation()
        {
            if (visualRoot == null) { gameObject.SetActive(false); return false; }
            rivalDeathFalling = true; rivalDeathPoseSettled = false; rivalDeathAt = Time.time;
            // Close rivals can keep an active rig while all skin renderers
            // are forced off. After death the AI no longer changes that band.
            rivalDeathPoseVisible = !detailedRenderingSuppressed && visualRoot.activeInHierarchy && rivalHips != null;
            if (rivalDeathPoseVisible)
            {
                RestoreRivalCompletedPose();
                rivalDeathPivot = rivalHips.position; rivalDeathGround = transform.position;
                if (rivalSupportValid && rivalSupportNormal.y >= .65f)
                    rivalDeathGround.y -= Vector3.Dot(rivalDeathGround - rivalSupportPoint, rivalSupportNormal) / rivalSupportNormal.y;
                vehicleFallOffset = VehicleFallOffset();
                rivalDeathPivotInVisual = visualRoot.transform.InverseTransformPoint(rivalDeathPivot);
                rivalDeathVisualRotation = visualRoot.transform.rotation;
                CacheRivalDeathBounds();
                CacheRivalDeathLeg(rivalLeftThigh, rivalLeftShin, rivalLeftFoot,
                    out rivalDeathLeftThigh, out rivalDeathLeftShin, out rivalDeathLeftFoot, out rivalDeathLeftReach);
                CacheRivalDeathLeg(rivalRightThigh, rivalRightShin, rivalRightFoot,
                    out rivalDeathRightThigh, out rivalDeathRightShin, out rivalDeathRightFoot, out rivalDeathRightReach);
                if (rivalHeldWeapon != null)
                {
                    rivalDeathWeaponOffset = rivalHeldWeapon.position - rivalDeathPivot;
                    rivalDeathWeaponRotation = rivalHeldWeapon.rotation;
                }
            }
            else if (rivalHeldWeapon != null && rivalHeldWeapon.gameObject.activeSelf)
            {
                // The weapon is a sibling of the model. A lethal hit can
                // disable the AI before LateUpdate hides it, even on pause.
                rivalHeldWeapon.gameObject.SetActive(false);
            }
            // A hidden actor may still own a dormant native rig/graph. It
            // also reaches the delayed, bounded retirement path below.
            if (rivalCorpsePresentation != null) rivalCorpsePresentation.Begin();
            return rivalDeathPoseVisible;
        }

        internal void TickRivalDeathPresentation()
        {
            if (!rivalDeathFalling) return;
            if (Time.timeScale <= 0f) { DrawRivalHeldWeapon(); DrawRivalHelmet(); return; }
            if (visualRoot == null) { rivalDeathFalling = false; gameObject.SetActive(false); return; }
            float elapsed = Time.time - rivalDeathAt;
            if (rivalDeathPoseVisible && !rivalDeathPoseSettled)
            {
                float fall = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / .72f));
                // Roll onto the left shoulder. The fitted rifle stays on the
                // upper side of the body instead of rotating its barrel through
                // the floor during a rigid forward tumble.
                Quaternion tumble = Quaternion.AngleAxis(87f * fall, transform.forward);
                Vector3 restPivot = rivalDeathGround + (vehicleFallOffset.sqrMagnitude > .01f
                    ? vehicleFallOffset : -transform.right * .35f);
                restPivot.y = RivalDeathFloorY(restPivot) + .25f;
                Vector3 pivot = Vector3.Lerp(rivalDeathPivot, restPivot, fall);
                if (vehicleFallOffset.sqrMagnitude > .01f)
                {
                    float flight = Mathf.Clamp01(elapsed / .72f);
                    pivot += vehicleFallOffset * (2f * flight - flight * flight - fall);
                    pivot.y += 1.25f * flight * (1f - flight);
                }
                visualRoot.transform.rotation = tumble * rivalDeathVisualRotation;
                visualRoot.transform.position = pivot - visualRoot.transform.TransformVector(rivalDeathPivotInVisual);
                // The final locomotion frame may have a knee raised or both
                // legs spread. Restore that captured local pose, then settle
                // each leg towards the already sampled floor during the fall.
                // This preserves segment lengths without a ragdoll, new ray,
                // graph evaluation, or accumulating IK changes across frames.
                float settle = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((elapsed - .12f) / .72f));
                SettleRivalDeathLeg(rivalLeftThigh, rivalLeftShin, rivalLeftFoot,
                    rivalDeathLeftThigh, rivalDeathLeftShin, rivalDeathLeftFoot,
                    pivot, rivalDeathLeftReach, .88f, .07f, .105f, settle);
                SettleRivalDeathLeg(rivalRightThigh, rivalRightShin, rivalRightFoot,
                    rivalDeathRightThigh, rivalDeathRightShin, rivalDeathRightFoot,
                    pivot, rivalDeathRightReach, .81f, -.035f, .185f, settle);
                if (rivalHeldWeapon != null && rivalHeldWeapon.gameObject.activeSelf)
                    rivalHeldWeapon.SetPositionAndRotation(pivot + tumble * rivalDeathWeaponOffset, tumble * rivalDeathWeaponRotation);
                RefreshRivalDeathBounds();
                // The animation graph is stopped. Keep this final pose until
                // retirement without repeating native bone/root mutations.
                rivalDeathPoseSettled = settle >= 1f;
            }
            if (rivalDeathPoseVisible) { DrawRivalHeldWeapon(); DrawRivalHelmet(); }
            if (elapsed < 3.2f || lastRigRetireFrame == Time.frameCount) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, true)) return;
            long retirementStarted = AarisMobileStreamingFrameGate.Timestamp();
#endif
            lastRigRetireFrame = Time.frameCount;
            rivalDeathFalling = false;
            // Detach the old animation output before another actor can own
            // this Animator. This delayed retirement is outside the kill
            // callback; no corpse native hierarchy is destroyed on a hit.
            if (graph.IsValid()) graph.Destroy();
            hasAnimations = false; visualBlend = 0f;
            if (detailedRenderers != null && authoredRendererForcedOff != null)
                for (int i = 0; i < detailedRenderers.Length; i++)
                    if (detailedRenderers[i] != null)
                        detailedRenderers[i].forceRenderingOff = authoredRendererForcedOff[i];
            if (detailedAnimator != null) detailedAnimator.enabled = authoredAnimatorEnabled;
            GameObject retired = visualRoot;
            if (rivalPoseReady)
            {
                retired.transform.localPosition = rivalVisualRestPosition;
                retired.transform.localRotation = rivalVisualRestRotation;
                retired.transform.localScale = rivalVisualRestScale;
            }
            visualRoot = null; visualBuilt = false;
            detailedRenderers = null; authoredRendererForcedOff = null;
            detailedAnimator = null; detailedRenderingSuppressed = false;
            ClearRivalPoseReferences();
            if (owner == null || !owner.RecycleRetiredRivalRig(retired))
            {
                retired.SetActive(false);
#if UNITY_ANDROID && !UNITY_EDITOR
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                Destroy(retired);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            AarisMobileStreamingFrameGate.RecordMeasuredWork(AarisMobileStreamingFrameGate.Work.RivalRig, retirementStarted);
#endif
            gameObject.SetActive(false);
        }

        private void CacheRivalDeathBounds()
        {
            rivalDeathBoundsReady = false;
            if (detailedRenderers == null || visualRoot == null) return;
            Matrix4x4 worldToActor = transform.worldToLocalMatrix;
            for (int i = 0; i < detailedRenderers.Length; i++)
            {
                if (!(detailedRenderers[i] is SkinnedMeshRenderer skin) || skin.sharedMesh == null) continue;
                Transform reference = skin.rootBone != null ? skin.rootBone : skin.transform;
                Bounds bound = AarisCharacterVisual.TransformPoseBounds(skin.localBounds,
                    worldToActor * reference.localToWorldMatrix);
                if (rivalDeathBoundsReady) rivalDeathInitialBounds.Encapsulate(bound);
                else { rivalDeathInitialBounds = bound; rivalDeathBoundsReady = true; }
            }
            rivalDeathActorToVisual = visualRoot.transform.worldToLocalMatrix * transform.localToWorldMatrix;
        }

        private void RefreshRivalDeathBounds()
        {
            if (!rivalDeathBoundsReady || detailedRenderers == null || visualRoot == null) return;
            Matrix4x4 worldToActor = transform.worldToLocalMatrix;
            // The root bone stays at the actor. Transform the original live
            // envelope by the real corpse tumble instead of leaving its head
            // outside the old upright box after the 87-degree shoulder roll.
            Bounds pose = AarisCharacterVisual.TransformPoseBounds(rivalDeathInitialBounds,
                worldToActor * visualRoot.transform.localToWorldMatrix * rivalDeathActorToVisual);
            float radius = owner != null ? owner.RivalLegSurfaceRadius : 0f;
            if (radius <= 0f && capsule != null) radius = capsule.radius;
            Vector3 scale = transform.lossyScale;
            radius /= Mathf.Max(.0001f, Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))));
            EncapsulateRivalDeathJoint(ref pose, rivalLeftThigh, worldToActor, radius);
            EncapsulateRivalDeathJoint(ref pose, rivalLeftShin, worldToActor, radius);
            EncapsulateRivalDeathJoint(ref pose, rivalLeftFoot, worldToActor, radius);
            EncapsulateRivalDeathJoint(ref pose, rivalRightThigh, worldToActor, radius);
            EncapsulateRivalDeathJoint(ref pose, rivalRightShin, worldToActor, radius);
            EncapsulateRivalDeathJoint(ref pose, rivalRightFoot, worldToActor, radius);
            for (int i = 0; i < detailedRenderers.Length; i++)
                if (detailedRenderers[i] is SkinnedMeshRenderer skin) skin.localBounds = pose;
        }

        private static void EncapsulateRivalDeathJoint(ref Bounds pose, Transform joint, Matrix4x4 worldToActor, float radius)
        {
            if (joint == null) return;
            pose.Encapsulate(new Bounds(worldToActor.MultiplyPoint3x4(joint.position), Vector3.one * (radius * 2f)));
        }

        private static void CacheRivalDeathLeg(Transform thigh, Transform shin, Transform foot,
            out Quaternion thighRotation, out Quaternion shinRotation, out Quaternion footRotation, out float reach)
        {
            thighRotation = thigh != null ? thigh.localRotation : Quaternion.identity;
            shinRotation = shin != null ? shin.localRotation : Quaternion.identity;
            footRotation = foot != null ? foot.localRotation : Quaternion.identity;
            reach = thigh != null && shin != null && foot != null
                ? Vector3.Distance(thigh.position, shin.position) + Vector3.Distance(shin.position, foot.position) : 0f;
        }

        private void SettleRivalDeathLeg(Transform thigh, Transform shin, Transform foot,
            Quaternion thighRotation, Quaternion shinRotation, Quaternion footRotation,
            Vector3 pivot, float reach, float extension, float foreOffset, float restingHeight, float settle)
        {
            if (thigh == null || shin == null || foot == null || reach < .1f) return;
            thigh.localRotation = thighRotation; shin.localRotation = shinRotation; foot.localRotation = footRotation;
            Vector3 target = pivot + transform.right * (reach * extension) + transform.forward * foreOffset;
            target.y = RivalDeathFloorY(target) + restingHeight;
            Quaternion boot = foot.rotation;
            SolveRivalLimb(thigh, shin, foot, Vector3.Lerp(foot.position, target, settle), transform.forward + Vector3.up * .12f);
            foot.rotation = boot;
        }

        private float RivalDeathFloorY(Vector3 location)
        {
            // The corpse spans more than a metre on a slope. Reuse the
            // verified support plane at each goal, not the actor's old y.
            Vector3 normal = rivalSupportValid ? rivalSupportNormal : Vector3.up;
            return rivalDeathGround.y - (normal.x * (location.x - rivalDeathGround.x) +
                normal.z * (location.z - rivalDeathGround.z)) / Mathf.Max(.65f, normal.y);
        }

        private void ClearRivalPoseReferences()
        {
            if (hitReceiver != null) hitReceiver.ClearHeadPose();
            rivalPoseReady = false;
            for (int i = 0; i < rivalProceduralBoneCount; i++) rivalProceduralBones[i] = default;
            rivalProceduralBoneCount = 0;
            rivalProceduralApplied = rivalCompletedPoseAvailable = false;
            rivalHips = rivalSpine = rivalChest = rivalHead = null;
            rivalHelmetVisible = false;
            rivalFittedHelmetMesh = null; rivalFittedHelmetMaterial = null;
            rivalLeftArm = rivalLeftForearm = rivalLeftHand = rivalLeftMiddle = rivalLeftThumb = null;
            rivalRightArm = rivalRightForearm = rivalRightHand = null;
            rivalLeftThigh = rivalLeftShin = rivalLeftFoot = rivalRightThigh = rivalRightShin = rivalRightFoot = null;
            rivalSupportValid = rivalLeftPlantLocked = rivalRightPlantLocked = false;
            rivalDeathBoundsReady = false;
            rivalActualVelocity = Vector3.zero; rivalActualSpeed = 0f; rivalBackpedalling = false;
            rivalMotionSampled = false;
            walkPlayable = sprintPlayable = default;
            rivalWalkSeconds = rivalWalkShare = 0f;
            rivalSprintSeconds = rivalSprintShare = 0f;
            if (rivalHeldWeapon != null) rivalHeldWeapon.gameObject.SetActive(false);
            if (owner != null) owner.BindRivalContactFeet(spatialSlot, null, null);
            PublishRivalFarHeadQuery();
        }
    }

    // Created with the detailed rig, never on damage or death. The AI remains
    // disabled immediately after elimination while this tiny existing component
    // finishes the visible fall. No ragdoll bodies or collider creation spikes.
    // Run after camera fire and live rigs, just before the director (280).
    // Once it submits, every visible corpse would redraw its gear separately.
    [DefaultExecutionOrder(279)]
    internal sealed class AarisRivalCorpsePresentation : MonoBehaviour
    {
        private AarisOfflineRival rival;
        internal void Bind(AarisOfflineRival value) { rival = value; enabled = false; }
        internal void Begin() { enabled = true; }
        private void LateUpdate()
        {
            if (rival == null) { enabled = false; return; }
            rival.TickRivalDeathPresentation();
        }
    }
}
