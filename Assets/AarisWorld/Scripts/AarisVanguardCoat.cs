using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>
    /// Tailored outerwear for the local tactical humanoid. Its coat panels
    /// share one opaque material and are weighted to four secondary bones.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(230)]
    public sealed class AarisVanguardCoat : MonoBehaviour
    {
        const int Hips = 0, Spine = 1, Chest = 2, Neck = 3;
        const int LeftForearm = 4, LeftHand = 5;
        const int RightForearm = 6, RightHand = 7;
        const int LeftTail = 8, LeftTip = 9, RightTail = 10, RightTip = 11;
        const int Navy = 0, Obsidian = 1, Silver = 2, Crimson = 3;
        const int NavyInset = 4, Gold = 5, Stitch = 6, Leather = 7;

        static Material sharedFinish;
        Transform actor, hips, chest, leftFoot, rightFoot;
        Transform[] bones;
        Transform leftTail, leftTip, rightTail, rightTip;
        Vector3 leftAnchor, rightAnchor;
        CharacterController controller;
        AarisBattleActions actions;
        Mesh garmentMesh;
        SkinnedMeshRenderer skin;
        float tailLength, lastYaw, turnLag, speedBlend, crouchBlend, proneBlend;
        Vector3 lastPosition;
        bool historyReady;

        /// <summary>Call once after the fitted humanoid and its first pose exist.</summary>
        internal static void Attach(Animator animator, Transform player)
        {
            if (animator == null || !animator.isHuman || player == null ||
                animator.GetComponentInChildren<AarisVanguardCoat>(true) != null)
                return;
            Transform hip = animator.GetBoneTransform(HumanBodyBones.Hips);
            Transform chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            if (hip == null || chest == null) return;
            var root = new GameObject("Midnight Vanguard Coat");
            root.layer = player.gameObject.layer;
            // Vertices and binding matrices are measured in actual metre-scale
            // world space, never the imported soldier's extreme FBX bind units.
            root.transform.SetParent(animator.transform, false);
            root.transform.SetPositionAndRotation(player.position, player.rotation);
            Vector3 inherited = root.transform.lossyScale;
            root.transform.localScale = new Vector3(
                1f / Mathf.Max(.0001f, Mathf.Abs(inherited.x)),
                1f / Mathf.Max(.0001f, Mathf.Abs(inherited.y)),
                1f / Mathf.Max(.0001f, Mathf.Abs(inherited.z)));
            var garment = root.AddComponent<AarisVanguardCoat>();
            if (!garment.Build(animator, player))
            {
                Destroy(root);
                return;
            }

            // The tailored inner chest panel and waist replace these
            // original layers. The body, pads and head use the existing skin.
            foreach (var renderer in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (renderer.name == "TacticalPouches" || renderer.name == "PlateCarrier")
                    renderer.enabled = false;
        }

        bool Build(Animator animator, Transform player)
        {
            actor = player;
            controller = player.GetComponent<CharacterController>();
            actions = player.GetComponent<AarisBattleActions>();
            hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            bones = new Transform[12];
            bones[Hips] = hips;
            bones[Spine] = animator.GetBoneTransform(HumanBodyBones.Spine) ?? hips;
            bones[Chest] = chest;
            bones[Neck] = animator.GetBoneTransform(HumanBodyBones.Neck) ?? chest;
            bones[LeftForearm] = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            bones[LeftHand] = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            bones[RightForearm] = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            bones[RightHand] = animator.GetBoneTransform(HumanBodyBones.RightHand);
            for (int i = 0; i < LeftTail; i++)
                if (bones[i] == null) return false;
            Transform leftArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform rightArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            if (leftArm == null || rightArm == null) return false;

            Vector3 hp = actor.InverseTransformPoint(hips.position);
            Vector3 cp = actor.InverseTransformPoint(chest.position);
            Vector3 np = actor.InverseTransformPoint(bones[Neck].position);
            Vector3 la = actor.InverseTransformPoint(leftArm.position);
            Vector3 ra = actor.InverseTransformPoint(rightArm.position);
            float shoulder = Mathf.Max(la.y, ra.y);
            float shoulderWidth = Mathf.Clamp(Mathf.Abs(la.x - ra.x) * .5f + .015f, .216f, .275f);
            float waist = hp.y + .055f;
            float knee = .51f;
            Transform lk = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform rk = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            if (lk != null && rk != null)
                knee = actor.InverseTransformPoint((lk.position + rk.position) * .5f).y;
            tailLength = Mathf.Clamp(waist - knee - .065f, .34f, .46f);
            Vector3 waistCentre = new Vector3(hp.x, waist, hp.z);
            Quaternion bindRotation = actor.rotation;
            leftTail = MakeBone("Coat Tail L", World(waistCentre + new Vector3(-.085f, 0f, -.025f)), bindRotation);
            rightTail = MakeBone("Coat Tail R", World(waistCentre + new Vector3(.085f, 0f, -.025f)), bindRotation);
            leftTip = MakeTip("Coat Hem L", leftTail, tailLength * .49f);
            rightTip = MakeTip("Coat Hem R", rightTail, tailLength * .49f);
            bones[LeftTail] = leftTail; bones[LeftTip] = leftTip;
            bones[RightTail] = rightTail; bones[RightTip] = rightTip;
            leftAnchor = hips.InverseTransformPoint(leftTail.position);
            rightAnchor = hips.InverseTransformPoint(rightTail.position);

            var mesh = new Tailoring(this);
            // Six shaped sections: hem, pinched waist, ribs, broad upper back,
            // shoulders, neckline. Front edges form an open long-coat silhouette.
            var centres = new[] {
                waistCentre,
                new Vector3(hp.x, waist + .12f, hp.z),
                Vector3.Lerp(hp, cp, .75f),
                new Vector3(cp.x, shoulder - .085f, cp.z),
                new Vector3(cp.x, shoulder + .018f, cp.z),
                new Vector3(np.x, np.y - .012f, np.z)
            };
            // Keep the real neckline authoritative. Uniformly forcing every
            // ring upward can push the coat shoulder through the jaw on short
            // neck rigs; tailor intermediate levels within the measured span.
            float neckline = np.y - .012f;
            float torsoSpan = Mathf.Max(.25f, neckline - waist);
            centres[1].y = waist + torsoSpan * .25f;
            centres[2].y = waist + torsoSpan * .52f;
            centres[3].y = waist + torsoSpan * .76f;
            centres[4].y = Mathf.Clamp(shoulder + .018f, waist + torsoSpan * .82f, neckline - .025f);
            centres[5].y = neckline;
            float[] radiiX = { .208f, .198f, .224f, shoulderWidth, shoulderWidth, .103f };
            float[] radiiZ = { .148f, .145f, .173f, .176f, .150f, .107f };
            BoneWeight[] torsoWeights = {
                Weight(Hips), Weight(Hips, Spine, .35f), Weight(Spine, Chest, .55f),
                Weight(Chest), Weight(Chest), Weight(Chest, Neck, .25f)
            };
            const int segments = 20;
            for (int r = 0; r < centres.Length - 1; r++)
                for (int s = 0; s < segments; s++)
                {
                    float a = Mathf.Lerp(28f, 332f, s / (float)segments);
                    float b = Mathf.Lerp(28f, 332f, (s + 1f) / segments);
                    int finish = s == 1 || s == segments - 2 ? Crimson :
                        s == 0 || s == segments - 1 ? Obsidian :
                        s == 7 || s == 12 ? NavyInset : Navy;
                    mesh.ShellQuad(centres[r], radiiX[r], radiiZ[r], centres[r + 1],
                        radiiX[r + 1], radiiZ[r + 1], a, b,
                        torsoWeights[r], torsoWeights[r + 1], finish);
                }

            // Raised lapels with a sharp satin edge; construction follows the
            // front opening and leaves the original tactical underlayer visible.
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 a = new Vector3(hp.x + side * .100f, waist + .08f, hp.z + .151f);
                Vector3 b = new Vector3(cp.x + side * .112f, shoulder - .12f, cp.z + .187f);
                Vector3 c = new Vector3(np.x + side * .073f, np.y + .008f, np.z + .101f);
                Vector3 d = new Vector3(cp.x + side * .203f, shoulder - .018f, cp.z + .143f);
                mesh.QuadLocal(a, b, d, c, Weight(Spine), Weight(Chest), Weight(Chest), Weight(Neck),
                    side < 0 ? Crimson : Obsidian);
                mesh.RibbonLocal(a, b, .004f, Weight(Spine), Weight(Chest), Silver);
                mesh.RibbonLocal(b, c, .004f, Weight(Chest), Weight(Neck), Silver);
            }

            // High collar is open at the throat and flares slightly outward.
            Vector3 collarBase = new Vector3(np.x, np.y - .014f, np.z);
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            float headY = head != null ? actor.InverseTransformPoint(head.position).y : np.y + .15f;
            Vector3 collarTop = collarBase + Vector3.up *
                Mathf.Clamp(headY - collarBase.y - .050f, .041f, .077f);
            for (int s = 0; s < 16; s++)
            {
                float a = Mathf.Lerp(46f, 314f, s / 16f), b = Mathf.Lerp(46f, 314f, (s + 1) / 16f);
                mesh.ShellQuad(collarBase, .103f, .109f, collarTop, .116f, .110f,
                    a, b, Weight(Chest, Neck, .7f), Weight(Neck),
                    s == 0 || s == 15 ? Crimson : Obsidian);
                mesh.ShellQuad(collarTop - Vector3.up * .006f, .117f, .111f,
                    collarTop, .117f, .111f, a, b, Weight(Neck), Weight(Neck), Silver);
            }

            // Belt is one narrow continuous part of the same skinned mesh.
            for (int s = 0; s < 24; s++)
            {
                float a = s * 15f, b = (s + 1) * 15f;
                mesh.ShellQuad(waistCentre + Vector3.up * .026f, .211f, .152f,
                    waistCentre + Vector3.up * .075f, .208f, .151f,
                    a, b, Weight(Hips), Weight(Hips), Leather);
            }
            mesh.PlateLocal(waistCentre + new Vector3(0f, .050f, .156f), .074f, .039f, Weight(Hips), Silver);
            mesh.PlateLocal(waistCentre + new Vector3(0f, .050f, .158f), .040f, .020f, Weight(Hips), Obsidian);

            BuildChestPanel(mesh, waistCentre, cp, shoulder);
            BuildCuff(mesh, LeftForearm, LeftHand);
            BuildCuff(mesh, RightForearm, RightHand);
            BuildTail(mesh, waistCentre, true);
            BuildTail(mesh, waistCentre, false);

            // A small graphic-shaped back insignia, physically part of the coat
            // rather than emissive geometry or a separate renderer.
            Vector3 back = new Vector3(cp.x, shoulder - .11f, cp.z - .195f);
            BoneWeight upperBack = Weight(Chest);
            Vector3 lowerPoint = back + new Vector3(0f, -.038f, -.006f);
            mesh.RibbonLocal(back + new Vector3(-.078f, .025f, 0f), lowerPoint,
                .015f, upperBack, upperBack, Silver);
            mesh.RibbonLocal(back + new Vector3(.078f, .025f, 0f), lowerPoint,
                .015f, upperBack, upperBack, Silver);
            mesh.RibbonLocal(back + new Vector3(-.058f, .060f, 0f),
                back + new Vector3(.058f, .060f, 0f), .018f, upperBack, upperBack, Crimson);
            mesh.RibbonLocal(back + new Vector3(-.030f, -.030f, -.005f),
                back + new Vector3(0f, -.055f, -.008f), .006f, upperBack, upperBack, Gold);
            mesh.RibbonLocal(back + new Vector3(.030f, -.030f, -.005f),
                back + new Vector3(0f, -.055f, -.008f), .006f, upperBack, upperBack, Gold);

            garmentMesh = mesh.Finish(bones);
            skin = gameObject.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = garmentMesh;
            skin.bones = bones;
            skin.rootBone = hips;
            skin.sharedMaterial = FinishMaterial();
            skin.quality = SkinQuality.Bone2;
            skin.updateWhenOffscreen = false;
            skin.shadowCastingMode = ShadowCastingMode.On;
            skin.receiveShadows = true;
            skin.lightProbeUsage = LightProbeUsage.BlendProbes;
            // Bounds are in root-bone space. A sphere-like world envelope stays
            // valid through upright, crouch, prone, turns and all tail travel.
            Vector3 centre = actor.position + actor.up * .9f;
            Bounds bound = new Bounds(hips.InverseTransformPoint(centre), Vector3.zero);
            for (int c = 0; c < 8; c++)
                bound.Encapsulate(hips.InverseTransformPoint(centre + new Vector3(
                    (c & 1) == 0 ? -1.65f : 1.65f,
                    (c & 2) == 0 ? -1.65f : 1.65f,
                    (c & 4) == 0 ? -1.65f : 1.65f)));
            skin.localBounds = bound;
            return skin.sharedMaterial != null;
        }

        void BuildTail(Tailoring mesh, Vector3 centre, bool left)
        {
            int root = left ? LeftTail : RightTail, tip = left ? LeftTip : RightTip;
            const int columns = 10;
            const int rows = 5;
            for (int r = 0; r < rows; r++)
            {
                float v0 = r / (float)rows, v1 = (r + 1f) / rows;
                BoneWeight w0 = TailWeight(v0, root, tip), w1 = TailWeight(v1, root, tip);
                for (int s = 0; s < columns; s++)
                {
                    float u0 = s / (float)columns, u1 = (s + 1f) / columns;
                    Vector3 p00 = TailPoint(centre, left, u0, v0), p10 = TailPoint(centre, left, u1, v0);
                    Vector3 p11 = TailPoint(centre, left, u1, v1), p01 = TailPoint(centre, left, u0, v1);
                    int finish = s == 0 ? Crimson : s == columns - 1 ? Obsidian :
                        s == 3 ? NavyInset : Navy;
                    mesh.QuadWorld(World(p00), World(p10), World(p11), World(p01),
                        actor.TransformDirection(TailNormal(centre, left, u0, v0)),
                        actor.TransformDirection(TailNormal(centre, left, u1, v0)),
                        actor.TransformDirection(TailNormal(centre, left, u1, v1)),
                        actor.TransformDirection(TailNormal(centre, left, u0, v1)),
                        w0, w0, w1, w1, finish);
                    // Narrow lining at the hem gives real fabric thickness and
                    // reads in motion without spending a second material pass.
                    if (r == rows - 1)
                        mesh.RibbonLocal(p01, p11, .006f, w1, w1, Stitch);
                }
                Vector3 edge0 = TailPoint(centre, left, 1f, v0), edge1 = TailPoint(centre, left, 1f, v1);
                mesh.RibbonLocal(edge0, edge1, .005f, w0, w1, Silver);
            }
        }

        Vector3 TailPoint(Vector3 centre, bool left, float u, float v)
        {
            float front = Mathf.Lerp(28f, 40f, v);
            float back = Mathf.Lerp(175f, 167f, v);
            float angle = Mathf.Lerp(front, back, u) * Mathf.Deg2Rad;
            float rx = Mathf.Lerp(.208f, .236f, v), rz = Mathf.Lerp(.148f, .173f, v);
            // Three broad, quiet folds provide cloth depth at gameplay scale;
            // no high-frequency geometry and no runtime vertex work.
            float fold = Mathf.Sin(u * Mathf.PI * 6f) * .014f * v;
            float x = Mathf.Sin(angle) * (rx + fold) * (left ? -1f : 1f);
            float z = Mathf.Cos(angle) * (rz + fold);
            float raisedEdge = Mathf.Abs(2f * u - 1f);
            float hemSweep = (.018f + .068f * raisedEdge * raisedEdge) * v * v;
            return centre + new Vector3(x, -tailLength * v + hemSweep, z);
        }

        Vector3 TailNormal(Vector3 centre, bool left, float u, float v)
        {
            Vector3 du = TailPoint(centre, left, Mathf.Min(1f, u + .005f), v) -
                TailPoint(centre, left, Mathf.Max(0f, u - .005f), v);
            Vector3 dv = TailPoint(centre, left, u, Mathf.Min(1f, v + .005f)) -
                TailPoint(centre, left, u, Mathf.Max(0f, v - .005f));
            Vector3 n = Vector3.Cross(du, dv).normalized;
            Vector3 radial = TailPoint(centre, left, u, v) - centre;
            radial.y = 0f;
            return Vector3.Dot(n, radial) >= 0f ? n : -n;
        }

        static BoneWeight TailWeight(float v, int root, int tip)
        {
            if (v <= .001f) return Weight(Hips);
            if (v < .4f) return Weight(Hips, root, Mathf.Clamp01(v / .28f));
            return Weight(root, tip, Mathf.SmoothStep(0f, 1f, (v - .4f) / .6f));
        }

        void BuildChestPanel(Tailoring mesh, Vector3 waist, Vector3 chestPosition, float shoulder)
        {
            float bottom = waist.y + .068f;
            float top = Mathf.Lerp(waist.y, shoulder, .74f);
            float depth = chestPosition.z + .157f;
            Vector3 a = new Vector3(waist.x - .103f, bottom, depth);
            Vector3 b = new Vector3(waist.x + .103f, bottom, depth);
            Vector3 c = new Vector3(chestPosition.x + .121f, top, depth + .013f);
            Vector3 d = new Vector3(chestPosition.x - .121f, top, depth + .013f);
            BoneWeight lower = Weight(Hips, Spine, .42f);
            BoneWeight upper = Weight(Chest);
            mesh.QuadLocal(a, b, c, d, lower, lower, upper, upper, Obsidian);
            for (int row = 1; row <= 4; row++)
            {
                float share = row / 5f;
                Vector3 left = Vector3.Lerp(a, d, share) + Vector3.right * .022f;
                Vector3 right = Vector3.Lerp(b, c, share) - Vector3.right * .022f;
                left.z += .005f;
                right.z += .005f;
                BoneWeight panelWeight = Weight(Spine, Chest, share);
                mesh.RibbonLocal(left, right, .011f, panelWeight, panelWeight, Leather);
            }
            mesh.RibbonLocal(d, c, .006f, upper, upper, Gold);
        }

        void BuildCuff(Tailoring mesh, int forearm, int hand)
        {
            Vector3 elbow = bones[forearm].position;
            Vector3 wrist = bones[hand].position;
            Vector3 axis = (wrist - elbow).normalized;
            Vector3 right = SleeveRight(axis);
            Vector3 forward = Vector3.Cross(right, axis).normalized;
            Vector3 from = Vector3.Lerp(elbow, wrist, .69f);
            Vector3 edge = Vector3.Lerp(elbow, wrist, .87f);
            Vector3 to = Vector3.Lerp(elbow, wrist, .94f);
            BoneWeight sleeveWeight = Weight(forearm);
            BoneWeight gloveWeight = Weight(forearm, hand, .16f);
            const int sides = 12;
            for (int i = 0; i < sides; i++)
            {
                float a = 2f * Mathf.PI * i / sides;
                float b = 2f * Mathf.PI * (i + 1) / sides;
                Vector3 n0 = right * Mathf.Cos(a) + forward * Mathf.Sin(a);
                Vector3 n1 = right * Mathf.Cos(b) + forward * Mathf.Sin(b);
                mesh.QuadWorld(from + n0 * .065f, from + n1 * .065f,
                    edge + n1 * .062f, edge + n0 * .062f, n0, n1, n1, n0,
                    sleeveWeight, sleeveWeight, gloveWeight, gloveWeight, Leather);
                mesh.QuadWorld(edge + n0 * .063f, edge + n1 * .063f,
                    to + n1 * .057f, to + n0 * .057f, n0, n1, n1, n0,
                    gloveWeight, gloveWeight, gloveWeight, gloveWeight, Crimson);
            }
        }

        Vector3 SleeveRight(Vector3 axis)
        {
            Vector3 right = Vector3.Cross(axis, actor.forward);
            if (right.sqrMagnitude < .01f) right = Vector3.Cross(axis, actor.up);
            if (right.sqrMagnitude < .01f) right = Vector3.Cross(axis, actor.right);
            return right.normalized;
        }

        Transform MakeBone(string name, Vector3 position, Quaternion rotation)
        {
            var t = new GameObject(name).transform;
            t.SetParent(transform, false); t.SetPositionAndRotation(position, rotation);
            return t;
        }
        static Transform MakeTip(string name, Transform parent, float length)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false); t.localPosition = Vector3.down * length;
            return t;
        }
        Vector3 World(Vector3 local) => actor.TransformPoint(local);

        void OnEnable() { historyReady = false; }
        void LateUpdate()
        {
            if (actor == null || hips == null || chest == null || skin == null) return;
            float rawDt = Time.deltaTime;
            if (rawDt <= .00001f) return;
            float dt = Mathf.Min(rawDt, .05f);
            Vector3 position = actor.position;
            float yaw = actor.eulerAngles.y;
            float yawRate = 0f;
            if (historyReady && (position - lastPosition).sqrMagnitude < 4f && rawDt < .35f)
                yawRate = Mathf.Clamp(Mathf.DeltaAngle(lastYaw, yaw) / rawDt, -480f, 480f);
            else { turnLag = 0f; speedBlend = 0f; }
            lastPosition = position; lastYaw = yaw; historyReady = true;
            Vector3 velocity = controller != null ? controller.velocity : Vector3.zero;
            float speed = Mathf.Sqrt(velocity.x * velocity.x + velocity.z * velocity.z);
            float follow = 1f - Mathf.Exp(-dt * 10f);
            speedBlend = Mathf.Lerp(speedBlend, Mathf.Clamp01(speed / 6f), follow);
            turnLag = Mathf.Lerp(turnLag, Mathf.Clamp(-yawRate * .025f, -9f, 9f), 1f - Mathf.Exp(-dt * 7f));
            float crouch = actions != null && actions.Stance == AarisBattleActions.PlayerStance.Crouching ? 1f : 0f;
            float prone = actions != null && actions.Stance == AarisBattleActions.PlayerStance.Prone ? 1f : 0f;
            crouchBlend = Mathf.Lerp(crouchBlend, crouch, 1f - Mathf.Exp(-dt * 9f));
            proneBlend = Mathf.Lerp(proneBlend, prone, 1f - Mathf.Exp(-dt * 7f));

            Vector3 torsoUp = (chest.position - hips.position).normalized;
            Vector3 up = Vector3.Slerp(actor.up, torsoUp, Mathf.Lerp(.25f, .95f, proneBlend));
            Vector3 leftPosition = hips.TransformPoint(leftAnchor), rightPosition = hips.TransformPoint(rightAnchor);
            // The existing rig already solved foot support. Reuse its plane;
            // the coat performs no raycasts, cloth collisions or physics work.
            if (leftFoot != null && rightFoot != null && controller != null && controller.isGrounded)
            {
                float floor = Mathf.Min(leftFoot.position.y, rightFoot.position.y) - .115f;
                // The low-cut panels keep a visible downward drape in crouch.
                // Reserve more thickness when the body lies on the ground.
                float radialClearance = .035f * crouchBlend + .14f * proneBlend;
                float available = Mathf.Min(leftPosition.y, rightPosition.y) - floor - .058f - radialClearance;
                float minTilt = Mathf.Acos(Mathf.Clamp01(available / Mathf.Max(.1f, tailLength))) * Mathf.Rad2Deg;
                if (minTilt > 1f)
                {
                    Vector3 clearUp = Quaternion.AngleAxis(minTilt, actor.right) * actor.up;
                    if (Vector3.Dot(clearUp, actor.forward) < 0f)
                        clearUp = Quaternion.AngleAxis(-minTilt, actor.right) * actor.up;
                    up = Vector3.Slerp(up, clearUp, Mathf.Clamp01(crouchBlend * .78f + proneBlend));
                }
            }
            Vector3 forward = Vector3.Cross(actor.right, up).normalized;
            if (forward.sqrMagnitude < .5f) forward = actor.forward;
            Quaternion frame = Quaternion.LookRotation(forward, up);
            float breeze = Mathf.Sin(Time.time * 1.65f) * .55f;
            float gait = Mathf.Sin(Time.time * 7.3f) * speedBlend * 1.5f;
            float lowDamping = 1f - proneBlend * .88f;
            float trail = (3f + speedBlend * 14f + crouchBlend * 5f) * (1f - proneBlend);
            leftTail.SetPositionAndRotation(leftPosition,
                frame * Quaternion.Euler(trail + gait, turnLag * lowDamping, -2f + breeze));
            rightTail.SetPositionAndRotation(rightPosition,
                frame * Quaternion.Euler(trail - gait, turnLag * lowDamping, 2f + breeze));
            float hemDrape = 3f + speedBlend * 8f - crouchBlend * 20f;
            leftTip.localRotation = Quaternion.Euler((hemDrape + breeze * 2f) * lowDamping,
                turnLag * .33f * lowDamping, -1f + gait * .5f);
            rightTip.localRotation = Quaternion.Euler((hemDrape - breeze * 2f) * lowDamping,
                turnLag * .33f * lowDamping, 1f - gait * .5f);
        }

        void OnDestroy()
        {
            if (garmentMesh != null) Destroy(garmentMesh);
        }

        static BoneWeight Weight(int a, int b = -1, float weightB = 0f)
        {
            if (b < 0) return new BoneWeight { boneIndex0 = a, weight0 = 1f };
            return weightB <= .5f
                ? new BoneWeight { boneIndex0 = a, boneIndex1 = b, weight0 = 1f - weightB, weight1 = weightB }
                : new BoneWeight { boneIndex0 = b, boneIndex1 = a, weight0 = weightB, weight1 = 1f - weightB };
        }

        static Material FinishMaterial()
        {
            // The serialized material keeps the mobile hero variant available
            // in player builds. Android imports its three ASTC atlases with mips.
            if (sharedFinish == null)
                sharedFinish = Resources.Load<Material>(
                    "AarisCharacters/Primary/TacticalSoldier/Vanguard/AarisVanguardCoat");
            return sharedFinish;
        }

        sealed class Tailoring
        {
            readonly AarisVanguardCoat owner;
            readonly List<Vector3> vertices = new List<Vector3>(2200);
            readonly List<Vector3> normals = new List<Vector3>(2200);
            readonly List<Vector2> uv = new List<Vector2>(2200);
            readonly List<BoneWeight> weights = new List<BoneWeight>(2200);
            readonly List<int> triangles = new List<int>(3300);
            public Tailoring(AarisVanguardCoat owner) { this.owner = owner; }

            public void ShellQuad(Vector3 ca, float xa, float za, Vector3 cb, float xb, float zb,
                float angleA, float angleB, BoneWeight wa, BoneWeight wb, int finish)
            {
                float a = angleA * Mathf.Deg2Rad, b = angleB * Mathf.Deg2Rad;
                Vector3 pa = ca + new Vector3(Mathf.Sin(a) * xa, 0, Mathf.Cos(a) * za);
                Vector3 pb = ca + new Vector3(Mathf.Sin(b) * xa, 0, Mathf.Cos(b) * za);
                Vector3 pc = cb + new Vector3(Mathf.Sin(b) * xb, 0, Mathf.Cos(b) * zb);
                Vector3 pd = cb + new Vector3(Mathf.Sin(a) * xb, 0, Mathf.Cos(a) * zb);
                float dy = Mathf.Max(.005f, cb.y - ca.y);
                float slopeX = (xb - xa) / dy, slopeZ = (zb - za) / dy;
                Vector3 na = ShellNormal(a, xa, za, slopeX, slopeZ);
                Vector3 nb = ShellNormal(b, xa, za, slopeX, slopeZ);
                Vector3 nc = ShellNormal(b, xb, zb, slopeX, slopeZ);
                Vector3 nd = ShellNormal(a, xb, zb, slopeX, slopeZ);
                QuadWorld(owner.World(pa), owner.World(pb), owner.World(pc), owner.World(pd),
                    owner.actor.TransformDirection(na), owner.actor.TransformDirection(nb),
                    owner.actor.TransformDirection(nc), owner.actor.TransformDirection(nd), wa, wa, wb, wb, finish);
            }
            static Vector3 ShellNormal(float angle, float x, float z, float dx, float dz)
            {
                float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
                return new Vector3(s / x, -s * s * dx / x - c * c * dz / z, c / z).normalized;
            }
            public void QuadLocal(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                BoneWeight wa, BoneWeight wb, BoneWeight wc, BoneWeight wd, int finish)
            {
                Vector3 aw = owner.World(a), bw = owner.World(b), cw = owner.World(c), dw = owner.World(d);
                Vector3 n = Vector3.Cross(bw - aw, dw - aw).normalized;
                if (Vector3.Dot(n, (aw + bw + cw + dw) * .25f - owner.hips.position) < 0f) n = -n;
                QuadWorld(aw, bw, cw, dw, n, n, n, n, wa, wb, wc, wd, finish);
            }
            public void QuadWorld(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd,
                BoneWeight wa, BoneWeight wb, BoneWeight wc, BoneWeight wd, int finish)
            {
                int start = vertices.Count;
                Add(a, na, wa, finish, 0, 0); Add(b, nb, wb, finish, 1, 0);
                Add(c, nc, wc, finish, 1, 1); Add(d, nd, wd, finish, 0, 1);
                bool reverse = Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0f;
                triangles.Add(start);
                triangles.Add(start + (reverse ? 2 : 1));
                triangles.Add(start + (reverse ? 1 : 2));
                triangles.Add(start);
                triangles.Add(start + (reverse ? 3 : 2));
                triangles.Add(start + (reverse ? 2 : 3));
            }
            void Add(Vector3 p, Vector3 n, BoneWeight w, int finish, float u, float v)
            {
                vertices.Add(owner.transform.InverseTransformPoint(p));
                normals.Add(owner.transform.InverseTransformDirection(n));
                weights.Add(w);
                // Wide atlas gutters protect cloth colour at normal TPP mip
                // levels. Thin metal seams sample the tile's central patch so
                // their narrow screen width cannot pull other tiles into a mip.
                if (finish == Silver || finish == Gold)
                { u = .49f + u * .02f; v = .49f + v * .02f; }
                uv.Add(new Vector2(((finish % 4) * 64f + 8f + u * 48f) / 256f,
                    ((finish / 4) * 64f + 8f + v * 48f) / 128f));
            }
            public void RibbonLocal(Vector3 a, Vector3 b, float width, BoneWeight wa, BoneWeight wb, int finish)
            {
                Vector3 line = (b - a).normalized;
                Vector3 normal = new Vector3((a.x + b.x) * .5f, 0f, (a.z + b.z) * .5f);
                if (normal.sqrMagnitude < .001f) normal = Vector3.forward;
                normal.Normalize();
                Vector3 side = Vector3.Cross(line, normal).normalized * (width * .5f);
                Vector3 lift = normal * .0015f;
                QuadLocal(a - side + lift, a + side + lift, b + side + lift, b - side + lift,
                    wa, wa, wb, wb, finish);
            }
            public void PlateLocal(Vector3 p, float width, float height, BoneWeight weight, int finish)
            {
                QuadLocal(p + new Vector3(-width*.5f,-height*.5f,0), p + new Vector3(width*.5f,-height*.5f,0),
                    p + new Vector3(width*.5f,height*.5f,0), p + new Vector3(-width*.5f,height*.5f,0),
                    weight, weight, weight, weight, finish);
            }
            public Mesh Finish(Transform[] bones)
            {
                var mesh = new Mesh { name = "Midnight Vanguard Tailored Coat" };
                mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uv);
                mesh.SetTriangles(triangles, 0); mesh.boneWeights = weights.ToArray();
                var bind = new Matrix4x4[bones.Length];
                for (int i = 0; i < bones.Length; i++) bind[i] = bones[i].worldToLocalMatrix * owner.transform.localToWorldMatrix;
                mesh.bindposes = bind;
                mesh.RecalculateTangents(); mesh.RecalculateBounds();
                mesh.UploadMeshData(false);
                return mesh;
            }
        }
    }
}
