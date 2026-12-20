// Copy into Assets/AarisWorld/Editor in a disposable hydrated project.
// Run with -batchmode -force-glcore -executeMethod AarisTreeTravelQA.Run
// and a fresh directory in AARIS_RENDER_PROBE_OUT.
#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class AarisTreeTravelQA
{
    private const int N = 256;
    public static void Run()
    {
        if (!Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Use a graphical batch Editor");
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.delayCall += Sample;
    }

    private static void Sample()
    {
        int exit = 1;
        var previous = RenderTexture.active;
        float saved = QualitySettings.lodBias;
        bool savedAsync = ShaderUtil.allowAsyncCompilation;
        var target = RenderTexture.GetTemporary(N, N, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, 1);
        var image = new Texture2D(N, N, TextureFormat.RGB24, false);
        var data = new TerrainData { heightmapResolution = 33, size = new Vector3(125, 10, 125) };
        try
        {
            string dir = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_OUT");
            if (string.IsNullOrEmpty(dir) || Directory.Exists(dir)) throw new IOException("Fresh output directory required");
            Directory.CreateDirectory(dir);
            ShaderUtil.allowAsyncCompilation = false;
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.48f, .52f, .56f);
            var sun = new GameObject("Daylight").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.5f;
            sun.transform.rotation = Quaternion.Euler(48f, 28f, 0f);
            sun.shadows = LightShadows.None;
            RenderSettings.sun = sun;
            var go = Terrain.CreateTerrainGameObject(data);
            var tile = go.GetComponent<Terrain>();
            tile.drawHeightmap = false;
            tile.treeDistance = 360f;
            tile.treeBillboardDistance = 40f;
            tile.treeCrossFadeLength = 25f;
            tile.treeMaximumFullLODCount = 50;
            var eye = new GameObject("Tree camera").AddComponent<Camera>();
            eye.enabled = false;
            eye.allowHDR = eye.allowMSAA = false;
            eye.aspect = 1f;
            eye.nearClipPlane = .1f;
            eye.farClipPlane = 580f;
            eye.clearFlags = CameraClearFlags.SolidColor;
            eye.backgroundColor = Color.blue;
            eye.targetTexture = target;
            eye.fieldOfView = 58f;
            Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.07f, .08f, 1f, 1f));
            QualitySettings.lodBias = .68f;
            var output = new StringBuilder("species,lod,step,pixels,delta,brightness\n");
            bool[] prior = new bool[N*N];
            int Record(string species, int level, int step)
            {
                eye.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0,0,N,N),0,0,false);
                int pixels = 0, difference = 0, brightness = 0, i = 0;
                foreach (var c in image.GetPixels32())
                {
                    if (c.r > 240 && c.b > 240 && c.g < 16) throw new InvalidDataException("Error shader");
                    bool present = c.r > 34 || c.g > 34 || c.b < 215;
                    if (present) { pixels++; brightness += c.g; }
                    if (present != prior[i]) difference++;
                    prior[i++] = present;
                }
                output.AppendLine($"{species},{level},{step},{pixels},{difference},{brightness}");
                if (step == -10 || step == 0 || step == 10 || step == 200 || step == 300)
                    File.WriteAllBytes(Path.Combine(dir,$"{species}-{level}-{step}.jpg"), image.EncodeToJPG(88));
                return pixels;
            }

            foreach (string path in new [] { "Conifer/Conifer", "Cypress/Cypress_Forest_Desktop",
                "Pines/Pine_A/Pine_A", "Pines/Pine_B/Pine_B", "Pines/Pine_C/Pine_C", "Pines/Pine_D/Pine_D",
                "DeepForest/DeepForestPine" })
            {
                string species = Path.GetFileName(path);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/TerrainDemoScene_URP/Prefabs/Trees/" + path + ".prefab");
                var group = prefab.GetComponentInChildren<LODGroup>();
                var lods = group.GetLODs();
                data.treeInstances = Array.Empty<TreeInstance>();
                data.treePrototypes = new[] { new TreePrototype { prefab = prefab } };
                data.SetTreeInstances(new[] { new TreeInstance { position = new Vector3(.5f, 0f, .5f),
                    prototypeIndex = 0, widthScale = 1f, heightScale = 1f, color = Color.white, lightmapColor = Color.white } }, true);
                tile.Flush();
                Vector3 pivot = new Vector3(62.5f, 0f, 62.5f) + group.localReferencePoint;
                for (int level = 0; level < 3; level++)
                {
                    // Sweep about the centre of the active transition band.
                    // For timed assets the boundary itself is the reference.
                    float h = lods[level].screenRelativeTransitionHeight;
                    if (!group.animateCrossFading)
                    {
                        float upper = level == 0 ? 1f : lods[level - 1].screenRelativeTransitionHeight;
                        h += .5f * (upper - h) * lods[level].fadeTransitionWidth;
                    }
                    float distance = .68f * group.size / (2f * Mathf.Tan(eye.fieldOfView * Mathf.Deg2Rad * .5f) * h);

                    for (int step = -15; step <= 15; step++)
                    {
                        eye.transform.position = pivot - Vector3.forward * (distance / (1f - step * .01f));
                        int drawn = Record(species, level, step);
                        if (drawn <= 0 && distance / (1f - step * .01f) < 230f)
                            throw new InvalidDataException($"Missing {species} LOD {level} step {step}");
                    }
                }
                int nearPixels = 0;
                foreach (int distance in new[] { 15, 30, 50, 85, 125, 160, 200, 230, 238, 239, 241, 265, 300, 330, 350, 355, 360, 365, 380 })
                {
                    eye.transform.position = pivot - Vector3.forward * distance;
                    int count = Record(species, 3, distance);
                    if (distance == 15) nearPixels = count;
                    if (distance <= 230 && (count == 0 || count > .99f*N*N))
                        throw new InvalidDataException($"Bad silhouette at {species}, {distance} m");
                    if (distance == 200 && count * 4 > nearPixels)
                        throw new InvalidDataException($"Distance sweep did not recede for {species}");
                }
                Debug.Log($"AARIS_TREE_CROSS {species} {group.fadeMode} animated={group.animateCrossFading}");
                File.WriteAllText(Path.Combine(dir, "samples.csv"), output.ToString());
            }
            Debug.Log("AARIS_TREE_CROSS_PASS");
            exit = 0;
        }
        catch (Exception e) { Debug.LogException(e); }
        finally
        {
            QualitySettings.lodBias = saved;
            ShaderUtil.allowAsyncCompilation = savedAsync;
            RenderTexture.active = previous;
            Object.DestroyImmediate(image);
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(data);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
