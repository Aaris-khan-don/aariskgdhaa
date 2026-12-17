using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Bone = UnityEngine.HumanBodyBones;
using Stance = Aaris.MapReview.AarisBattleActions.PlayerStance;

namespace Aaris.MapReview.Editor
{
    // Dedicated batch Editor process only. Capture all views BEFORE advancing
    // the simulation. Wall time spent in ReadPixels must not advance a stride.
    public static partial class AarisPoseFrames
    {
        private const string ContactKey = "pose.contactReview";
        private enum ReviewStep
        {
            Idle, Walk, Run, Sprint, Brake, Crouch, Sneak, Prone, Crawl, Rest, Rise, LieDown, Kneel, Stand
        }
        private static readonly string[] ContactStages = Enum.GetNames(typeof(ReviewStep));
        private static string firstContactFailure;
        private static float Intent(ReviewStep step) => step switch
        {
            ReviewStep.Walk => .38f,
            ReviewStep.Run or ReviewStep.Sprint or ReviewStep.Sneak or ReviewStep.Crawl => 1f,
            _ => 0f
        };
        private static int stageFrame, lastReviewFrame, previousRate;
        private static Animator reviewRig;
        private static SkinnedMeshRenderer outfit;
        private static Mesh baked;
        private static BoneWeight[] skinWeights;
        private static readonly List<Vector3> vertices = new List<Vector3>();

        public static void CaptureGroundContacts()
        {
            if (!Application.isBatchMode || !AarisNativePresentationIsolation.Requested)
                throw new InvalidOperationException("Use batchmode and AARIS_POSE_QA_RENDERING=isolated");
            SessionState.SetBool(ContactKey, true);
            // Let the Editor create its default Search database before
            // requesting Play on a freshly imported project.
            EditorApplication.delayCall += () => EditorApplication.delayCall += CaptureBatch;
        }

        private static void BeginContactReview(AarisThirdPersonPlayer player, AarisBattleActions battle)
        {
            firstContactFailure = null;
            Application.logMessageReceived += ObserveContactErrors;
            previousRate = Time.captureFramerate;
            Time.captureFramerate = 30;
            AarisMobileSubjectVisualQA.PrepareAirfieldPortrait(player);
            var inventory = player.GetComponent<AarisWeaponInventory>();
            if (inventory.HasGun && !inventory.ToggleFists())
                throw new InvalidOperationException("Unable to select unarmed locomotion");
            reviewRig = player.GetComponentInChildren<Animator>();
            outfit = player.GetComponentInChildren<AarisVanguardCoat>()?.GetComponent<SkinnedMeshRenderer>();
            if (outfit == null || reviewRig == null || !reviewRig.isHuman)
                throw new InvalidOperationException("Missing dressed Humanoid");
            baked = new Mesh();
            skinWeights = outfit.sharedMesh.boneWeights;
            File.WriteAllText(Dir + "/contacts.csv",
                "stage,frame,speed,minMesh,hips,chest,head,leftHand,rightHand,leftKnee,rightKnee,leftFoot,rightFoot," +
                "leftSide,rightSide,leftBend,rightBend,leftX,leftZ,rightX,rightZ,leftKneeZ,rightKneeZ,lowestBone\n");
            ContactStage(player, battle, 0);
            stageFrame = -12; // Let the rig settle after the QA teleport.
        }

        private static void ContactStage(AarisThirdPersonPlayer player, AarisBattleActions battle, int n)
        {
            stageFrame = 0;
            lastReviewFrame = Time.frameCount;
            SessionState.SetInt("pose.step", n);
            Phase(ContactStages[n]);
            player.CancelAutoSprint();
            var step = (ReviewStep)n;
            var stance = step switch
            {
                ReviewStep.Crouch or ReviewStep.Sneak or ReviewStep.Kneel => Stance.Crouching,
                ReviewStep.Prone or ReviewStep.Crawl or ReviewStep.Rest or ReviewStep.LieDown => Stance.Prone,
                _ => Stance.Standing
            };
            if (!battle.TrySetStance(stance))
                throw new InvalidOperationException("Stance rejected at " + ContactStages[n]);
            player.SetEditorLocomotionQAInput(Vector2.up * Intent(step));
            if (step == ReviewStep.Sprint) player.ToggleAutoSprint();
        }

        private static void ReviewContacts(AarisThirdPersonPlayer player, AarisBattleActions battle, int n)
        {
            if (Time.frameCount == lastReviewFrame) return;
            lastReviewFrame = Time.frameCount;
            int tick = ++stageFrame;
            if (tick <= 0) return;
            var root = player.transform;
            var capsule = player.GetComponent<CharacterController>();
            if (!Physics.Raycast(root.position + Vector3.up * .55f, Vector3.down,
                out var hit, 1.25f, Physics.DefaultRaycastLayers & ~(1 << player.gameObject.layer),
                QueryTriggerInteraction.Ignore)) throw new InvalidOperationException("No ground beneath player");
            Vector3 normal = hit.normal;
            Vector3 Point(Bone b) => reviewRig.GetBoneTransform(b).position;
            float Gap(Vector3 p) => Vector3.Dot(p - hit.point, normal);
            Vector3 l = Point(Bone.LeftUpperLeg), r = Point(Bone.RightUpperLeg);
            Vector3 lk = Point(Bone.LeftLowerLeg), rk = Point(Bone.RightLowerLeg);
            Vector3 lf = Point(Bone.LeftFoot), rf = Point(Bone.RightFoot);
            Vector3 side = Vector3.ProjectOnPlane(r - l, normal).normalized;
            Vector3 forward = Vector3.Cross(side, normal);
            outfit.BakeMesh(baked);
            baked.GetVertices(vertices);
            float min = float.PositiveInfinity;
            Matrix4x4 world = outfit.transform.localToWorldMatrix;
            int lowest = 0;
            for (int i = 0; i < vertices.Count; i++)
            {
                float gap = Gap(world.MultiplyPoint3x4(vertices[i]));
                if (gap < min) { min = gap; lowest = i; }
            }
            float speed = Vector3.ProjectOnPlane(capsule.velocity, normal).magnitude;
            var row = new[] { speed, min, Gap(Point(Bone.Hips)), Gap(Point(Bone.Chest)), Gap(Point(Bone.Head)),
                Gap(Point(Bone.LeftHand)), Gap(Point(Bone.RightHand)), Gap(lk), Gap(rk), Gap(lf), Gap(rf),
                Vector3.Dot(lk - l, side), Vector3.Dot(rk - r, side),
                Vector3.Angle(lk - l, lf - lk), Vector3.Angle(rk - r, rf - rk),
                lf.x, lf.z, rf.x, rf.z, Vector3.Dot(lk - l, forward), Vector3.Dot(rk - r, forward), skinWeights[lowest].boneIndex0 };
            string line = ContactStages[n] + "," + tick;
            foreach (var value in row)
            {
                if (!float.IsFinite(value)) throw new InvalidOperationException("Non-finite pose");
                line += "," + value.ToString("F4", System.Globalization.CultureInfo.InvariantCulture);
            }
            File.AppendAllText(Dir + "/contacts.csv", line + "\n");
            // Collect the remaining frames even after a bad sample so
            // adjacent views and the CSV remain useful for diagnosis.
            var step = (ReviewStep)n;
            bool moving = Intent(step) > 0f;
            bool transition = !moving && step != ReviewStep.Idle;
            bool settled = tick >= 24;
            float flare = Mathf.Max(Mathf.Abs(Vector3.Dot(lk - l, side)), Mathf.Abs(Vector3.Dot(rk - r, side)));
            bool squat = step == ReviewStep.Crouch || step == ReviewStep.Kneel;
            bool lying = step == ReviewStep.Prone || step == ReviewStep.Rest || step == ReviewStep.LieDown;
            string failure = null;
            if (min < -.005f) failure = "outfit below floor";
            else if (flare > .30f) failure = "lateral knee flare";
            else if (settled && (squat || step == ReviewStep.Sneak) &&
                (Vector3.Dot(lk - l, forward) < 0f || Vector3.Dot(rk - r, forward) < 0f))
                failure = "reversed knee";
            else if (settled && squat && (Mathf.Abs(Gap(lf) - Gap(rf)) > .025f || min > .018f))
                failure = "uneven boot support";
            else if (settled && lying && (Gap(Point(Bone.Hips)) > .19f || Gap(lk) > .18f || Gap(rk) > .18f))
                failure = "prone hover";
            if (failure != null && firstContactFailure == null)
                firstContactFailure = step + " frame " + tick + " " + failure;
            if (tick == 36 || (moving && (tick == 19 || tick == 25 || tick == 31)) ||
                (transition && (tick == 3 || tick == 6 || tick == 10 || tick == 15 || tick == 21)))
                ReviewViews(player, hit, ContactStages[n] + "_" + tick.ToString("D2"), tick == 36, n == 0);
            if (tick < 36) return;
            if (battle.IsStanceTransitioning || !capsule.isGrounded || (moving && speed < .5f))
                throw new InvalidOperationException("Invalid motor state at " + ContactStages[n]);
            if (n + 1 < ContactStages.Length) ContactStage(player, battle, n + 1);
            else EndContactReview(player, firstContactFailure);
        }

        private static void ReviewViews(AarisThirdPersonPlayer player, RaycastHit hit,
            string name, bool orbit, bool warmup)
        {
            const int size = 480;
            var cam = Camera.main;
            var saved = cam.transform;
            Vector3 position = saved.position;
            Quaternion rotation = saved.rotation;
            var target = cam.targetTexture;
            var active = RenderTexture.active;
            float fov = cam.fieldOfView;
            var rt = RenderTexture.GetTemporary(size, size, 24);
            var image = new Texture2D(size, size, TextureFormat.RGB24, false);
            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            try
            {
                plane.GetComponent<Collider>().enabled = false;
                plane.layer = player.gameObject.layer;
                plane.transform.SetPositionAndRotation(hit.point, Quaternion.FromToRotation(Vector3.up, hit.normal));
                material.color = new Color(.31f, .34f, .36f);
                plane.GetComponent<Renderer>().sharedMaterial = material;
                cam.fieldOfView = 43f;
                Vector3 head = reviewRig.GetBoneTransform(Bone.Head).position;
                Vector3 centre = hit.point + Vector3.up * Mathf.Clamp((head.y - hit.point.y) * .55f, .33f, .92f);
                for (int view = 0; view < (orbit ? 5 : 2); view++)
                {
                    Vector3 dir = Quaternion.AngleAxis(90f * view, Vector3.up) * player.transform.forward;
                    if (view == 4) dir = Vector3.up + dir * .05f;
                    Vector3 offset = dir * 3.15f + Vector3.up * .32f;
                    saved.SetPositionAndRotation(centre + offset, Quaternion.LookRotation(-offset, Vector3.up));
                    if (warmup && view == 0) RenderIsolatedPose(cam, rt, true);
                    RenderIsolatedPose(cam, rt, false);
                    RenderTexture.active = rt;
                    image.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    image.Apply(false);
                    RequirePortraitContent(image);
                    File.WriteAllBytes(Dir + "/" + name + "_" + view + ".jpg", image.EncodeToJPG(90));
                }
            }
            finally
            {
                saved.SetPositionAndRotation(position, rotation);
                cam.fieldOfView = fov;
                cam.targetTexture = target;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(plane);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(image);
            }
        }

        private static void ObserveContactErrors(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                firstContactFailure ??= type + " while reviewing contacts, see Editor log";
        }

        private static void EndContactReview(AarisThirdPersonPlayer player, string failure)
        {
            Application.logMessageReceived -= ObserveContactErrors;
            Time.captureFramerate = previousRate;
            player.CancelAutoSprint();
            player.ClearEditorLocomotionQAInput();
            if (baked != null) Object.DestroyImmediate(baked);
            Finish(failure == null ? "SUCCESS_CONTACT_REVIEW" : "CONTACT_REVIEW_FAILED " + failure);
        }
    }
}
