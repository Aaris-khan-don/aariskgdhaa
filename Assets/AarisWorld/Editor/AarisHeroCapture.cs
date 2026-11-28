using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    [InitializeOnLoad]
    public static class AarisHeroCapture
    {
        private const string SessionKey = "Aaris.HeroCapture.State";
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly string Output = Environment.GetEnvironmentVariable("AARIS_HERO_CAPTURE_DIR");
        private static readonly List<string> Evidence = new List<string>();
        private static double started;
        private static float settledAt;
        private static int phase, errors, lastFrame = -1;
        private static AarisMobileSubjectVisualQA.ContactPhoto feet;
        private static AarisThirdPersonPlayer portraitPlayer;

        static AarisHeroCapture() { EditorApplication.update += Tick; }

        public static void Run()
        {
            Directory.CreateDirectory(Output);
            EditorSceneManager.OpenScene(AarisExplorerBuild.ScenePath, OpenSceneMode.Single);
            SessionState.SetFloat(SessionKey + ".deadline", (float)EditorApplication.timeSinceStartup + 690f);
            SessionState.SetString(SessionKey, "start");
            EditorApplication.isPlaying = true;
        }

        private static void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++;
        }

        private static void Tick()
        {
            string state = SessionState.GetString(SessionKey, "");
            if (state.Length == 0) return;
            if (state == "pass" || state == "fail")
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.EraseString(SessionKey);
                EditorApplication.Exit(state == "pass" ? 0 : 1);
                return;
            }
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(SessionKey + ".deadline", 0f))
            { Finish("Capture deadline expired at phase " + phase); return; }
            if (!EditorApplication.isPlaying || Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            try
            {
                if (state == "start")
                {
                    started = EditorApplication.timeSinceStartup;
                    SessionState.SetString(SessionKey, "running");
                    Application.logMessageReceived += OnLog;
                }
                var drop = Object.FindFirstObjectByType<AarisOfflineDrop>();
                if (drop == null) return;
                var player = drop.GetComponent<AarisThirdPersonPlayer>();
                if (player == null) return;
                double elapsed = EditorApplication.timeSinceStartup - started;
                if (!drop.HasLanded)
                {
                    if (drop.Phase == AarisOfflineDrop.DropPhase.InPlane && elapsed > 1.6)
                        drop.OnAction();
                    else if (drop.Phase == AarisOfflineDrop.DropPhase.Freefall && elapsed > 3)
                        drop.OnAction();
                    else if (drop.Phase == AarisOfflineDrop.DropPhase.Gliding && phase == 0)
                    {
                        foreach (Terrain terrain in Terrain.activeTerrains)
                        {
                            Vector3 p = player.transform.position, origin = terrain.transform.position;
                            Vector3 size = terrain.terrainData.size;
                            if (p.x < origin.x || p.z < origin.z || p.x > origin.x + size.x || p.z > origin.z + size.z) continue;
                            var capsule = player.GetComponent<CharacterController>();
                            capsule.enabled = false;
                            p.y = origin.y + terrain.SampleHeight(p) + 3f;
                            player.transform.position = p;
                            capsule.enabled = true;
                            phase = 1;
                            break;
                        }
                    }
                    return;
                }
                var visual = player.GetComponent<AarisCharacterVisual>();
                if (visual == null || !visual.HasWorkingHumanoid) return;
                if (phase < 2)
                {
                    AarisMobileSubjectVisualQA.PrepareAirfieldPortrait(player);
                    var inventory = player.GetComponent<AarisWeaponInventory>();
                    if (inventory.HasGun && !inventory.ToggleFists())
                        throw new InvalidOperationException("Could not select the production unarmed idle");
                    settledAt = Time.time;
                    phase = 2;
                    return;
                }
                if (phase == 2 && Time.time - settledAt > 1.4f && AarisMobileSubjectVisualQA.HasPlantedBoots(player))
                {
                    portraitPlayer = player;
                    feet = AarisMobileSubjectVisualQA.ReviewFootContacts(player, Output);
                    phase = 3;
                    return;
                }
                if (phase == 3 && feet.ReadWhenReady())
                {
                    feet.Dispose();
                    feet = null;
                    var rig = portraitPlayer.transform.Find("AarisRiggedCharacterVisual");
                    CapturePortraits(portraitPlayer.transform, visual, rig.GetComponentInChildren<Animator>());
                    Finish(null);
                }
            }
            catch (Exception e) { Finish(e.ToString()); }
        }

        private static void CapturePortraits(Transform actor, AarisCharacterVisual visual, Animator animator)
        {
            Light sun = RenderSettings.sun;
            if (sun == null || !sun.enabled || sun.intensity <= 0f)
                throw new InvalidOperationException("Original airfield daylight is unavailable");
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            Evidence.Add("editor=" + Application.unityVersion + " graphics=" + SystemInfo.graphicsDeviceType + "/" + SystemInfo.graphicsDeviceName);
            foreach (string flag in new[] { "tacticalSoldierLoaded", "realisticSoldierLoaded" })
                Evidence.Add(flag + "=" + typeof(AarisCharacterVisual).GetField(flag, PrivateInstance).GetValue(visual));
            Evidence.Add("frame=" + Time.frameCount + " poseTime=" + (Time.time - settledAt).ToString("F4") + " actor=" + actor.position.ToString("F4") + " rotation=" + actor.eulerAngles.ToString("F4"));
            Evidence.Add("head=" + head.position.ToString("F4") + " headForward=" + head.forward.ToString("F4") + " sun=" + sun.intensity.ToString("F3") + " daylight=" + (-sun.transform.forward).ToString("F4"));
            foreach (var skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!skin.enabled || skin.forceRenderingOff || skin.sharedMesh == null) continue;
                Evidence.Add("mesh=" + skin.name + " vertices=" + skin.sharedMesh.vertexCount + " slots=" + skin.sharedMesh.subMeshCount +
                    " tangent=" + skin.sharedMesh.HasVertexAttribute(VertexAttribute.Tangent) + " bounds=" + skin.bounds);
                foreach (var material in skin.sharedMaterials)
                {
                    if (material == null) continue;
                    var map = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : null;
                    var normal = material.HasProperty("_BumpMap") ? material.GetTexture("_BumpMap") : null;
                    Evidence.Add("slot=" + material.name + " shader=" + material.shader.name + " base=" + (map == null ? "-" : map.name) +
                        " normal=" + (normal == null ? "-" : normal.name) + " keywords=" + string.Join(",", material.shaderKeywords));
                }
            }
            var camera = new GameObject("QA hero portrait camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.Skybox;
            camera.fieldOfView = 39f;
            camera.nearClipPlane = .035f;
            camera.farClipPlane = 185f;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            Vector3 forward = Vector3.ProjectOnPlane(actor.forward, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 face = head.position + Vector3.up * .095f + forward * .055f;
            Vector3 body = actor.position + Vector3.up * 1.04f;
            float direct = sun.intensity;
            const int width = 800, height = 736;
            var frame = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
            RenderTexture prior = RenderTexture.active;
            try
            {
                camera.targetTexture = frame;
                camera.aspect = (float)width / height;
                foreach (string label in new[] { "sun", "shade" })
                {
                    // Keep the original sky, fog, environment and camera for
                    // both exposures. Isolate the map sun for reproducible shade.
                    sun.intensity = label == "sun" ? direct : 0f;
                    Photo(camera, frame, pixels, face, forward * .61f + side * .055f + Vector3.up * .012f, label + "_face");
                    Photo(camera, frame, pixels, body, forward * 3.34f + Vector3.up * .13f, label + "_front");
                    Photo(camera, frame, pixels, body, forward * 2.48f + side * 2.22f + Vector3.up * .26f, label + "_quarter");
                    Photo(camera, frame, pixels, body, -forward * 3.34f + side * .32f + Vector3.up * .23f, label + "_back");
                }
            }
            finally
            {
                sun.intensity = direct;
                camera.targetTexture = null;
                RenderTexture.active = prior;
                RenderTexture.ReleaseTemporary(frame);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(camera.gameObject);
            }
        }

        private static void Photo(Camera camera, RenderTexture target, Texture2D pixels, Vector3 aim, Vector3 offset, string name)
        {
            camera.transform.SetPositionAndRotation(aim + offset, Quaternion.LookRotation(-offset));
            camera.Render();
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            pixels.Apply();
            File.WriteAllBytes(Path.Combine(Output, name + ".png"), pixels.EncodeToPNG());
        }

        private static void Finish(string failure)
        {
            feet?.Dispose();
            feet = null;
            Application.logMessageReceived -= OnLog;
            bool passed = failure == null && errors == 0;
            Evidence.Add("runtimeErrors=" + errors);
            if (failure != null) Evidence.Add(failure);
            Evidence.Add(passed ? "AARIS_HERO_CAPTURE_PASS" : "AARIS_HERO_CAPTURE_FAIL");
            File.WriteAllLines(Path.Combine(Output, "capture-report.txt"), Evidence);
            Debug.Log(Evidence[Evidence.Count - 1] + " runtimeErrors=" + errors);
            SessionState.SetString(SessionKey, passed ? "pass" : "fail");
            EditorApplication.isPlaying = false;
        }
    }
}
