#if UNITY_EDITOR
using System;
using System.Collections.Generic;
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

        public static void CaptureTerrainStances()
        {
            if (!Application.isBatchMode || AarisNativePresentationIsolation.Requested)
                throw new InvalidOperationException("Requires a full-scene batch Editor");
            SessionState.SetBool(TerrainKey, true);
            EditorApplication.delayCall += () => EditorApplication.delayCall += CaptureBatch;
        }

        private static void SelectSlope()
        {
            foreach (var tile in Terrain.activeTerrains)
            {
                var data = tile.terrainData;
                Vector3 o = tile.transform.position;
                for (int z = 10; z < 90; z += 3)
                for (int x = 10; x < 90; x += 3)
                {
                    float u = x * .01f, v = z * .01f;
                    float slope = data.GetSteepness(u, v);
                    if (slope < 14f || slope > 22f) continue;
                    Vector3 p = o + new Vector3(u * data.size.x, data.GetInterpolatedHeight(u, v), v * data.size.z);
                    if (p.y < -30f || !Physics.Raycast(p + Vector3.up * 4f, Vector3.down,
                        out var hit, 5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                        !(hit.collider is TerrainCollider) || Mathf.Abs(hit.point.y - p.y) > .1f) continue;
                    if (Physics.CheckSphere(p + Vector3.up * 2.5f, 2.1f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                    slopeTile = tile;
                    slopePoint = hit.point;
                    uphill = Vector3.ProjectOnPlane(-hit.normal, Vector3.up).normalized;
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
                    Time.captureFramerate = 30;
                    baked = new Mesh();
                    outfit = player.GetComponentInChildren<AarisVanguardCoat>()?.GetComponent<SkinnedMeshRenderer>();
                    if (outfit == null) throw new InvalidOperationException("No dressed mesh");
                    skinWeights = outfit.sharedMesh.boneWeights;
                    worstGroundGap = float.PositiveInfinity;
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
            if (tick == 12 || tick == 36 || tick == 66)
            {
                var requested = tick == 12 ? Stance.Crouching : tick == 36 ? Stance.Prone : Stance.Standing;
                if (!battle.TrySetStance(requested)) throw new InvalidOperationException("Rejected " + requested);
            }
            if (tick == 32 || tick == 60)
            {
                if (!cap.isGrounded || battle.IsStanceTransitioning ||
                    battle.Stance != (tick == 32 ? Stance.Crouching : Stance.Prone))
                    throw new InvalidOperationException("Invalid terrain pose");
                outfit.BakeMesh(baked);
                baked.GetVertices(vertices);
                Matrix4x4 world = outfit.transform.localToWorldMatrix;
                float min = float.PositiveInfinity;
                int lowest = 0;
                float baseY = slopeTile.transform.position.y;
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 p = world.MultiplyPoint3x4(vertices[i]);
                    float clearance = p.y - baseY - slopeTile.SampleHeight(p);
                    if (!float.IsFinite(clearance)) throw new InvalidOperationException("Nonfinite ground gap");
                    if (clearance < min) { min = clearance; lowest = i; }
                }
                worstGroundGap = Mathf.Min(min, worstGroundGap);
                string shot = "terrain-" + slopeView + "-" + battle.Stance;
                Log("MAP_POSE " + shot + " min=" + min.ToString("F4") +
                    " bone=" + outfit.bones[skinWeights[lowest].boneIndex0].name +
                    " feet=" + player.transform.position.ToString("F3"));
                TerrainPhoto(player, shot, battle.Stance == Stance.Prone ? .35f : .74f);
            }
            if (tick < 90) return;
            slopeTick = 0;
            if (++slopeView < 4) return;
            Time.captureFramerate = previousRate;
            Object.DestroyImmediate(baked);
            Finish(worstGroundGap >= -.015f ? "SUCCESS_TERRAIN_POSES" :
                "TERRAIN_PENETRATION_" + worstGroundGap.ToString("F4"));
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
            var rt = RenderTexture.GetTemporary(800, 540, 24);
            var image = new Texture2D(800, 540, TextureFormat.RGB24, false);
            try
            {
                Vector3 centre = player.transform.position + Vector3.up * eye;
                Vector3 dir = player.transform.right;
                if (Vector3.Dot(dir, uphill) > .5f) dir = -dir;
                Vector3 offset = dir * 3.1f + Vector3.up * .50f;
                t.SetPositionAndRotation(centre + offset, Quaternion.LookRotation(-offset));
                cam.fieldOfView = 39f;
                RenderIsolatedPose(cam, rt, true);
                RenderIsolatedPose(cam, rt, false);
                RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, 800, 540), 0, 0, false);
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
