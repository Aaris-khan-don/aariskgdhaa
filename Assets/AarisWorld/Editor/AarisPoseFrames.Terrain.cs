#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;
using Stance = Aaris.MapReview.AarisBattleActions.PlayerStance;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Unlike the actor portraits, these views include the saved terrain.
    // Measure the dressed mesh against the height field at each vertex.
    public static partial class AarisPoseFrames
    {
        private const string TerrainKey = "pose.terrainReview";
        private static Terrain slopeTile;
        private static Vector3 slopePoint, uphill;
        private static int slopeView, slopeTick, slopeLastFrame;
        private static float worstGroundGap;
        private static Vector3 previousLeftKnee, previousRightKnee;
        private static float peakKneeStep, peakGazeAngle, minimumHeadGap;

        private static Transform[] slopeBones;
        private static byte[] slopeParts;
        private static bool movingTrial, walkIn, stopAndGo;
        private static Vector3 walkStart;
        private static int sampledFrames, photoPhases;
        private static AarisOfflineDrop.DropPhase? waitingForPhoto;
        private static float posePhaseBegan;
        private static bool PhotographDrop => !MetricsOnly &&
            Environment.GetEnvironmentVariable("AARIS_POSE_FLIGHT") == "1";
        private static bool MetricsOnly =>
            SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;

        public static void CaptureTerrainStances()
        {
            if (!Application.isBatchMode || AarisNativePresentationIsolation.Requested)
                throw new InvalidOperationException("Requires a full-scene batch Editor");
            SessionState.SetBool(TerrainKey, true);
            EditorApplication.delayCall += () => EditorApplication.delayCall += CaptureBatch;
        }

        private static void SelectSlope()
        {
            var tiles = Terrain.activeTerrains;
            Array.Sort(tiles, (a, b) =>
            {
                int x = a.transform.position.x.CompareTo(b.transform.position.x);
                return x != 0 ? x : a.transform.position.z.CompareTo(b.transform.position.z);
            });
            string degrees = Environment.GetEnvironmentVariable("AARIS_POSE_MIN_SLOPE");
            int minSlope = string.IsNullOrEmpty(degrees) ? 14 : int.Parse(degrees);
            int maxSlope = string.IsNullOrEmpty(degrees) ? 22 : minSlope + 3;
            foreach (var tile in tiles)
            {
                var data = tile.terrainData;
                Vector3 o = tile.transform.position;
                for (int z = 10; z < 90; z += 3)
                for (int x = 10; x < 90; x += 3)
                {
                    float u = x * .01f, v = z * .01f;
                    float slope = data.GetSteepness(u, v);
                    if (slope < minSlope || slope > maxSlope) continue;
                    Vector3 p = o + new Vector3(u * data.size.x, data.GetInterpolatedHeight(u, v), v * data.size.z);
                    if (p.y < -30f || !Physics.Raycast(p + Vector3.up * 4f, Vector3.down,
                        out var hit, 5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                        !(hit.collider is TerrainCollider) || Mathf.Abs(hit.point.y - p.y) > .1f) continue;
                    if (Physics.CheckSphere(p + Vector3.up * 2.5f, 2.1f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                    slopeTile = tile;
                    slopePoint = hit.point;
                    uphill = Vector3.ProjectOnPlane(-hit.normal, Vector3.up).normalized;
                    if (uphill.sqrMagnitude < .5f) uphill = Vector3.forward;
                    Log("TERRAIN site=" + slopePoint.ToString("F3") + " slope=" + slope);
                    return;
                }
            }
            throw new InvalidOperationException("No clear map slope");
        }

        private static void ReviewSlope(AarisThirdPersonPlayer player, AarisBattleActions battle)
        {
            if (Time.frameCount == slopeLastFrame) return;
            slopeLastFrame = Time.frameCount;
            int tick = slopeTick++;
            var cap = player.GetComponent<CharacterController>();
            if (tick == 0)
            {
                if (slopeView == 0)
                {
                    SelectSlope();
                    previousRate = Time.captureFramerate;
                    stopAndGo = Environment.GetEnvironmentVariable("AARIS_POSE_STOP_AND_GO") == "1";
                    Time.captureFramerate = stopAndGo ? 15 : 30;
                    baked = new Mesh();
                    outfit = player.GetComponentInChildren<AarisVanguardCoat>()?.GetComponent<SkinnedMeshRenderer>();
                    if (outfit == null) throw new InvalidOperationException("No dressed mesh");
                    skinWeights = outfit.sharedMesh.boneWeights;
                    slopeBones = outfit.bones;
                    slopeParts = new byte[slopeBones.Length];
                    for (int i = 0; i < slopeBones.Length; i++)
                    {
                        string bone = slopeBones[i].name;
                        if (bone.Contains("Foot") || bone.Contains("Toe")) slopeParts[i] = 1;
                        else if (bone.Contains("Leg")) slopeParts[i] = 2;
                    }
                    walkIn = stopAndGo || Environment.GetEnvironmentVariable("AARIS_POSE_WALK_IN") == "1";
                    movingTrial = walkIn || Environment.GetEnvironmentVariable("AARIS_POSE_TRAVEL") == "1";
                    reviewRig = player.GetComponentInChildren<Animator>();
                    File.WriteAllText(Path.Combine(Dir, "terrain.csv"),
                        "direction,tick,stance,grounded,mesh,boot,leg,lowestBone,armed,hip,knee,elbow\n");
                    worstGroundGap = float.PositiveInfinity;
                    minimumHeadGap = float.PositiveInfinity;
                    peakKneeStep = peakGazeAngle = 0f;
                }
                cap.enabled = false;
                player.transform.SetPositionAndRotation(slopePoint + Vector3.up * .15f,
                    Quaternion.LookRotation(Quaternion.AngleAxis(90f * slopeView, Vector3.up) * uphill));
                cap.enabled = true;
                player.ResumeFromAerialDrop();
                player.CancelAutoSprint();
                player.SetEditorLocomotionQAInput(Vector2.zero);
                Physics.SyncTransforms();
                cap.Move(Vector3.down * .4f);
            }
            // Walk into the button press using the actual motor. Starting
            // movement after the squat misses the loaded step at entry.
            if (walkIn && tick == 3)
            {
                walkStart = player.transform.position;
                player.SetEditorLocomotionQAInput(Vector2.up);
            }
            // Release forward immediately after the tap. Wait until settled,
            // then start walking or crawling again before the next tap.
            if (stopAndGo && (tick == 13 || tick == 37))
                player.SetEditorLocomotionQAInput(Vector2.zero);
            if (stopAndGo && (tick == 32 || tick == 61))
                player.SetEditorLocomotionQAInput(Vector2.up);
            if (tick == 8)
            {
                var inventory = player.GetComponent<AarisWeaponInventory>();
                bool armed = Environment.GetEnvironmentVariable("AARIS_POSE_FISTS") != "1";
                if (!inventory.HasAnyGun && !inventory.TryPickup(
                    new AarisWeaponState(AarisWeaponCatalog.Get("AssaultRifle"), 73419u), out _))
                    throw new InvalidOperationException("Cannot equip test rifle");
                if (inventory.HasGun != armed && !inventory.ToggleFists())
                    throw new InvalidOperationException("Cannot change weapon state");
                Log("MAP_SUITE hz=" + Time.captureFramerate + " travel=" + movingTrial + " armed=" + inventory.HasGun +
                    " gun=" + inventory.Current.Spec.id);
            }
            if (tick == 12 || tick == 36 || tick == 66)
            {
                if (walkIn)
                {
                    Vector3 travel = Vector3.ProjectOnPlane(player.transform.position - walkStart, Vector3.up);
                    float speed = Vector3.ProjectOnPlane(cap.velocity, Vector3.up).magnitude;
                    Log($"WALK_IN view={slopeView} tick={tick} travel={travel.magnitude:F3} speed={speed:F3}");
                    if (!cap.isGrounded || !float.IsFinite(speed) || speed < .1f ||
                        !float.IsFinite(travel.sqrMagnitude) || travel.sqrMagnitude < .01f)
                        throw new InvalidOperationException("Missing movement before stance change");
                    walkStart = player.transform.position;
                }
                var requested = tick == 12 ? Stance.Crouching : tick == 36 ? Stance.Prone : Stance.Standing;
                if (!battle.TrySetStance(requested)) throw new InvalidOperationException("Rejected " + requested);
            }
            if (movingTrial && (tick == 68 || (!walkIn && (tick == 18 || tick == 48))))
                player.SetEditorLocomotionQAInput(tick == 68 ? Vector2.zero : Vector2.up);
            bool portrait = tick == 32 || tick == 60;
            if (portrait)
            {
                if (!cap.isGrounded || battle.IsStanceTransitioning ||
                    battle.Stance != (tick == 32 ? Stance.Crouching : Stance.Prone))
                    throw new InvalidOperationException("Invalid terrain pose");
            }
            if (tick >= 10)
            {
                outfit.BakeMesh(baked);
                baked.GetVertices(vertices);
                Matrix4x4 world = outfit.transform.localToWorldMatrix;
                float min = float.PositiveInfinity;
                float boot = float.PositiveInfinity, leg = float.PositiveInfinity;
                int lowest = 0;
                float baseY = slopeTile.transform.position.y;
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 p = world.MultiplyPoint3x4(vertices[i]);
                    float clearance = p.y - baseY - slopeTile.SampleHeight(p);
                    if (!float.IsFinite(clearance)) throw new InvalidOperationException("Nonfinite ground gap");
                    byte part = slopeParts[skinWeights[i].boneIndex0];
                    if (part == 1) boot = Mathf.Min(boot, clearance);
                    if (part == 2) leg = Mathf.Min(leg, clearance);
                    if (clearance < min) { min = clearance; lowest = i; }
                }
                if (!float.IsFinite(leg) || !float.IsFinite(boot))
                    throw new InvalidOperationException("Missing leg or boot geometry");
                string bone = slopeBones[skinWeights[lowest].boneIndex0].name;
                float Height(HumanBodyBones joint)
                {
                    Vector3 position = reviewRig.GetBoneTransform(joint).position;
                    return position.y - baseY - slopeTile.SampleHeight(position);
                }
                File.AppendAllText(Path.Combine(Dir, "terrain.csv"), string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4:F5},{5:F5},{6:F5},{7},{8},{9:F4},{10:F4},{11:F4}\n",
                    slopeView, tick, battle.Stance, cap.isGrounded, min, boot, leg, bone, battle.IsArmed,
                    Height(HumanBodyBones.Hips),
                    Mathf.Min(Height(HumanBodyBones.LeftLowerLeg), Height(HumanBodyBones.RightLowerLeg)),
                    Mathf.Min(Height(HumanBodyBones.LeftLowerArm), Height(HumanBodyBones.RightLowerArm))));
                sampledFrames++;
                worstGroundGap = Mathf.Min(min, worstGroundGap);
                // Track the actual animation between the stills. A valid
                // boot contact can hide a knee that swung out for one frame.
                Vector3 Knee(HumanBodyBones joint) => player.transform.InverseTransformPoint(
                    reviewRig.GetBoneTransform(joint).position);
                Vector3 left = Knee(HumanBodyBones.LeftLowerLeg);
                Vector3 right = Knee(HumanBodyBones.RightLowerLeg);
                if (tick > 10)
                {
                    float step = Mathf.Max(Vector3.Distance(left, previousLeftKnee),
                        Vector3.Distance(right, previousRightKnee));
                    if (!float.IsFinite(step)) throw new InvalidOperationException("Nonfinite knee motion");
                    // Compare displacement over the same 1/30 s interval at both test rates.
                    peakKneeStep = Mathf.Max(peakKneeStep, step * Time.captureFramerate / 30f);
                }
                previousLeftKnee = left;
                previousRightKnee = right;
                float headGap = Height(HumanBodyBones.Head);
                if (!float.IsFinite(headGap)) throw new InvalidOperationException("Nonfinite head height");
                minimumHeadGap = Mathf.Min(minimumHeadGap, headGap);
                if (portrait)
                {
                    string shot = "terrain-" + slopeView + "-" + battle.Stance;
                    Vector3 gaze = player.GetComponent<AarisCharacterVisual>().EditorGazeDirection;
                    Vector3 aim = player.transform.forward;
                    if (battle.Stance == Stance.Prone)
                    {
                        var ray = new Ray(player.transform.position + Vector3.up, Vector3.down);
                        if (!slopeTile.GetComponent<TerrainCollider>().Raycast(ray, out var floor, 2f))
                            throw new InvalidOperationException("Missing terrain beneath player");
                        aim = Vector3.ProjectOnPlane(aim, floor.normal);
                    }
                    float angle = Vector3.Angle(gaze, aim);
                    if (gaze.sqrMagnitude < .5f || !float.IsFinite(angle))
                        throw new InvalidOperationException("Missing player eye direction");
                    peakGazeAngle = Mathf.Max(peakGazeAngle, angle);
                    Log("MAP_POSE " + shot + " min=" + min.ToString("F4") +
                        " bone=" + bone + " feet=" + player.transform.position.ToString("F3"));
                    if (battle.Stance == Stance.Prone && battle.IsArmed)
                    {
                        var rifle = player.GetComponent<AarisWeaponInventory>().Current;
                        Vector3 tip = rifle.transform.TransformPoint(Vector3.forward *
                            (rifle.Spec.presentationLengthMetres * .62f));
                        float muzzleGap = tip.y - baseY - slopeTile.SampleHeight(tip);
                        Log("MAP_MUZZLE " + shot + " gap=" + muzzleGap.ToString("F4"));
                        if (!float.IsFinite(muzzleGap) || muzzleGap < 0f)
                            throw new InvalidOperationException("Resting muzzle below ground");
                    }
                    if (!MetricsOnly) TerrainPhoto(player, shot, battle.Stance == Stance.Prone ? .35f : .74f);
                }
                if (walkIn && tick == 90 && (!cap.isGrounded || battle.IsStanceTransitioning ||
                    battle.Stance != Stance.Standing))
                    throw new InvalidOperationException("Did not regain standing after crawl");
                if (walkIn && !MetricsOnly)
                {
                    // The unmodified follow view shows what a player sees.
                    // The side view exposes boot and knee contact mid-blend.
                    if (portrait) TerrainPhoto(player, $"follow-{slopeView}-{tick}", -1f);
                    if (tick == 11 || tick == 16 || tick == 41 || tick == 46 ||
                        tick == 51 || tick == 73 || tick == 90)
                        TerrainPhoto(player, $"step-{slopeView}-{tick}",
                            tick <= 41 || tick == 90 ? .84f : .52f);
                }
            }
            if (tick < 90) return;
            slopeTick = 0;
            if (++slopeView < 4) return;
            Time.captureFramerate = previousRate;
            Object.DestroyImmediate(baked);
            Log("MAP_FRAMES " + sampledFrames + " min=" + worstGroundGap.ToString("F4"));
            Log($"MAP_ANATOMY kneeStep={peakKneeStep:F4} gazeAngle={peakGazeAngle:F2} headGap={minimumHeadGap:F4}");
            if (((!movingTrial || walkIn) && peakKneeStep > .30f) ||
                peakGazeAngle > 22f || minimumHeadGap < .135f)
            {
                Finish("TERRAIN_POSE_ALIGNMENT_FAILED");
                return;
            }
            float minimumGap = walkIn ? 0f : -.005f;
            Finish(sampledFrames == 324 && worstGroundGap >= minimumGap ? "SUCCESS_TERRAIN_POSES" :
                "TERRAIN_PENETRATION_" + worstGroundGap.ToString("F4"));
        }

        private static bool AwaitFlightPhoto(AarisThirdPersonPlayer player, AarisOfflineDrop drop)
        {
            if (!PhotographDrop) return false;
            var phase = drop.Phase;
            if (phase != AarisOfflineDrop.DropPhase.InPlane && phase != AarisOfflineDrop.DropPhase.Freefall &&
                phase != AarisOfflineDrop.DropPhase.Gliding) return false;
            int flag = 1 << (int)phase;
            if ((photoPhases & flag) != 0) return false;
            if (waitingForPhoto != phase)
            {
                waitingForPhoto = phase;
                posePhaseBegan = Time.time;
            }
            if (Time.time - posePhaseBegan < .7f) return true;
            photoPhases |= flag;
            if (player.AimCamera == null) throw new InvalidOperationException("No active camera");
            Log("FLIGHT " + phase + " forward=" + player.AimCamera.transform.forward.ToString("F3"));
            TerrainPhoto(player, "flight-" + phase, -1f);
            return false;
        }

        private static void TerrainPhoto(AarisThirdPersonPlayer player, string name, float eye)
        {
            Camera cam = player.AimCamera;
            Transform t = cam.transform;
            Vector3 position = t.position;
            Quaternion rotation = t.rotation;
            float fov = cam.fieldOfView;
            var saved = cam.targetTexture;
            var active = RenderTexture.active;
            int width = eye < 0f ? 960 : 800;
            var rt = RenderTexture.GetTemporary(width, 540, 24);
            var image = new Texture2D(width, 540, TextureFormat.RGB24, false);
            try
            {
                if (eye >= 0f)
                {
                    Vector3 centre = player.transform.position + Vector3.up * eye;
                    Vector3 dir = player.transform.right;
                    if (Vector3.Dot(dir, uphill) > .5f) dir = -dir;
                    Vector3 offset = dir * 3.1f + Vector3.up * .50f;
                    t.SetPositionAndRotation(centre + offset, Quaternion.LookRotation(-offset));
                    cam.fieldOfView = 39f;
                }
                RenderIsolatedPose(cam, rt, true);
                RenderIsolatedPose(cam, rt, false);
                RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, width, 540), 0, 0, false);
                image.Apply(false);
                RequirePortraitContent(image);
                File.WriteAllBytes(Path.Combine(Dir, name + ".jpg"), image.EncodeToJPG(85));
            }
            finally
            {
                t.SetPositionAndRotation(position, rotation);
                cam.fieldOfView = fov;
                cam.targetTexture = saved;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(image);
            }
        }
    }
}
#endif
