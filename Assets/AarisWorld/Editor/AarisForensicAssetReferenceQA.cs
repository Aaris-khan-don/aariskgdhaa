#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Read-only native reference audit. Distinguishes missing runtime components
    /// from unused vendor prefabs and hidden material authoring metadata.
    /// Run in a dedicated idle batch Editor; never saves scenes or repairs assets.
    /// </summary>
    public static class AarisForensicAssetReferenceQA
    {
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-forensic-asset-reference-qa");
        private static readonly string[] FlaggedGuids =
        {
            "50237962b3ea329438780553008c1e4f",
            "2604d658e60cd9948ae5544d939ad153",
            "fcf7219bab7fe46a1ad266029b2fee19",
            "c509dbaa7b6f416409e3195321a2187e",
            "aa486462e6be1764e89c788ba30e61f7",
            "da692e001514ec24dbc4cca1949ff7e8",
            "8067cb133919b42a3b9dac88315a0c4e",
            "04a340464487e4a03b3225dd0fb88e01",
            "83c2ed844a8c74b779a4c823d16594b1",
            "660fdbc36e7821441ae59ba505528011"
        };
        private static readonly string[] FlaggedNativeAssets =
        {
            "Assets/TerrainDemoScene_URP/Readme.asset",
            "Assets/TerrainDemoScene_URP/Terrain/Palettes/TerrainDemo_Palette.asset",
            "Assets/AarisWorld/Generated/TacticalBush.mat",
            "Assets/TerrainDemoScene_URP/Prefabs/Details/Materials/Bush_Red.mat",
            "Assets/TerrainDemoScene_URP/Prefabs/Rocks/Materials/Rock_A.mat"
        };

        [Serializable]
        private sealed class MissingComponent
        {
            public string asset, hierarchy;
            public int count;
            public bool activeSelf, activeInHierarchy, editorOnlySubtree, runtimeReachable;
        }
        [Serializable]
        private sealed class AssetScan
        {
            public string path, kind, error;
            public bool loaded, runtimeReachable;
            public int gameObjects, renderers, missingComponents, runtimeMissingComponents;
        }
        [Serializable]
        private sealed class MaterialScan
        {
            public string path, name, shader, shaderPath, firstOwner;
            public bool runtimeReachable, hasShader, errorShader, supportChecked, supported;
        }
        [Serializable]
        private sealed class MissingMaterial
        {
            public string asset, hierarchy;
            public int slot;
            public bool runtimeReachable;
        }
        [Serializable]
        private sealed class GuidScan
        {
            public string guid, resolvedPath, mainAssetType;
            public bool runtimeDependency;
            public List<string> enabledSceneDependencies = new List<string>();
        }
        [Serializable]
        private sealed class NativeAssetScan
        {
            public string path, mainAssetType, error;
            public int missingScriptableObjects = -1;
            public bool runtimeDependency;
        }
        [Serializable]
        private sealed class Report
        {
            public string result = "RUNNING", unityVersion, graphicsDevice, failure;
            public string scope = "Native Editor scan of all enabled build scenes and every .prefab under Assets, including inactive objects. Runtime reachability is enabled-scene dependencies plus Resources prefab dependencies, excluding Editor folders and EditorOnly subtrees. No Play Mode, handset, dynamic AssetBundle or visual-quality claim.";
            public string materialScope = "Shared materials reached by scanned renderers, terrain templates and enabled-scene skyboxes; no texture enumeration, pixel readback or explicit texture loads. Loading a scene/prefab may naturally load its dependencies. Shader.isSupported is skipped with GraphicsDeviceType.Null. Shader and null-material findings are diagnostic because runtime code can replace authored materials before rendering.";
            public string passGate = "All scenes/prefabs inspected, no runtime-reachable missing MonoBehaviour, no native Error/Exception/Assert and no audit exception. Unused vendor prefab and missing ScriptableObject metadata findings remain visible and are not runtime failures.";
            public int enabledBuildScenes, prefabAssets, scannedGameObjects, scannedRenderers;
            public int runtimeMissingComponents, otherMissingComponents, failedAssetLoads;
            public int nativeErrors, nativeWarnings, inspectedMaterials, runtimeShaderFindings;
            public int runtimeNullMaterialSlots, otherNullMaterialSlots;
            public bool graphicsSupportChecked;
            public List<AssetScan> scenes = new List<AssetScan>();
            public List<AssetScan> prefabs = new List<AssetScan>();
            public List<MissingComponent> missingComponents = new List<MissingComponent>();
            public List<MissingMaterial> missingMaterials = new List<MissingMaterial>();
            public List<MaterialScan> materials = new List<MaterialScan>();
            public List<GuidScan> guids = new List<GuidScan>();
            public List<NativeAssetScan> nativeAssets = new List<NativeAssetScan>();
            public List<string> errorMessages = new List<string>();
        }

        private static Report report;
        private static readonly HashSet<string> runtimeDependencies = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, HashSet<string>> sceneDependencies =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private static readonly Dictionary<int, MaterialScan> inspectedMaterials = new Dictionary<int, MaterialScan>();
        private static readonly List<Material> materialScratch = new List<Material>(16);

        [MenuItem("Aaris/CI/Audit native asset references")]
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("DEDICATED_IDLE_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE");

            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output, "progress.txt"), "START native asset reference audit\n");
            report = new Report
            {
                unityVersion = Application.unityVersion,
                graphicsDevice = SystemInfo.graphicsDeviceType.ToString(),
                graphicsSupportChecked = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null
            };
            runtimeDependencies.Clear();
            sceneDependencies.Clear();
            inspectedMaterials.Clear();
            materialScratch.Clear();
            Application.logMessageReceived += ObserveLog;
            try
            {
                var scenes = new List<string>();
                foreach (EditorBuildSettingsScene setting in EditorBuildSettings.scenes)
                    if (setting.enabled && !string.IsNullOrEmpty(setting.path))
                    {
                        scenes.Add(setting.path);
                        var dependencies = new HashSet<string>(
                            AssetDatabase.GetDependencies(setting.path, true), StringComparer.Ordinal);
                        sceneDependencies[setting.path] = dependencies;
                        foreach (string dependency in dependencies) runtimeDependencies.Add(dependency);
                    }
                scenes.Sort(StringComparer.Ordinal);
                report.enabledBuildScenes = scenes.Count;
                if (scenes.Count == 0) throw new InvalidOperationException("NO_ENABLED_BUILD_SCENES");

                var prefabs = new List<string>();
                // Enumerate paths instead of the importer type filter so a
                // malformed prefab cannot disappear from the audit inventory.
                foreach (string path in AssetDatabase.GetAllAssetPaths())
                {
                    if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                        !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    prefabs.Add(path);
                    if (!IsEditorPath(path) && path.IndexOf("/Resources/", StringComparison.Ordinal) >= 0)
                        foreach (string dependency in AssetDatabase.GetDependencies(path, true))
                            runtimeDependencies.Add(dependency);
                }
                prefabs.Sort(StringComparer.Ordinal);
                report.prefabAssets = prefabs.Count;
                if (prefabs.Count == 0) throw new InvalidOperationException("NO_PREFAB_ASSETS");

                foreach (string path in scenes) ScanScene(path);
                foreach (string path in prefabs) ScanPrefab(path);
                InspectFlaggedGuidResolution();
                InspectFlaggedNativeAssets();

                foreach (MaterialScan material in report.materials)
                    if (material.runtimeReachable &&
                        (!material.hasShader || material.errorShader ||
                         material.supportChecked && !material.supported))
                        report.runtimeShaderFindings++;
                report.inspectedMaterials = report.materials.Count;
                bool success = report.runtimeMissingComponents == 0 &&
                    report.failedAssetLoads == 0 && report.nativeErrors == 0;
                report.result = success ? "PASS_RUNTIME_COMPONENTS" : "FAIL";
                if (!success) report.failure = "Inspect missingComponents, failed asset scans and native errorMessages.";
            }
            catch (Exception error)
            {
                report.result = "FAIL";
                report.failure = error.ToString();
            }
            finally
            {
                Application.logMessageReceived -= ObserveLog;
                materialScratch.Clear();
                inspectedMaterials.Clear();
                runtimeDependencies.Clear();
                sceneDependencies.Clear();
                File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
                Note("RESULT=" + report.result + " runtimeMissing=" + report.runtimeMissingComponents +
                    " otherMissing=" + report.otherMissingComponents + " shaderFindings=" +
                    report.runtimeShaderFindings + " nativeErrors=" + report.nativeErrors);
            }
            EditorApplication.Exit(report.result == "PASS_RUNTIME_COMPONENTS" ? 0 : 1);
        }

        private static void ObserveLog(string message, string stack, LogType kind)
        {
            if (kind == LogType.Warning) { report.nativeWarnings++; return; }
            if (kind != LogType.Error && kind != LogType.Exception && kind != LogType.Assert) return;
            report.nativeErrors++;
            report.errorMessages.Add(kind + ": " + message + "\n" + stack);
        }

        private static void Note(string text) =>
            File.AppendAllText(Path.Combine(Output, "progress.txt"), text + "\n");

        private static bool IsEditorPath(string path) =>
            path.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsRuntimeDependency(string path) =>
            !IsEditorPath(path) && runtimeDependencies.Contains(path);

        private static bool InEditorOnlySubtree(Transform node)
        {
            for (Transform current = node; current != null; current = current.parent)
                if (current.gameObject.CompareTag("EditorOnly")) return true;
            return false;
        }

        private static string Hierarchy(Transform node)
        {
            string value = node.name + "[" + node.GetSiblingIndex() + "]";
            for (Transform parent = node.parent; parent != null; parent = parent.parent)
                value = parent.name + "[" + parent.GetSiblingIndex() + "]/" + value;
            return value;
        }

        private static void ScanScene(string path)
        {
            var scan = new AssetScan { path = path, kind = "EnabledBuildScene", runtimeReachable = true };
            report.scenes.Add(scan);
            Scene previousActive = SceneManager.GetActiveScene();
            Scene scene = SceneManager.GetSceneByPath(path);
            bool owned = !scene.IsValid() || !scene.isLoaded;
            try
            {
                if (owned) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                scan.loaded = scene.IsValid() && scene.isLoaded;
                if (!scan.loaded) throw new InvalidOperationException("SCENE_NOT_LOADED");
                foreach (GameObject root in scene.GetRootGameObjects()) ScanHierarchy(root, scan);
                // RenderSettings reads the active scene. Select in memory to
                // inspect its skybox, then restore the prior selection below.
                if (SceneManager.SetActiveScene(scene) && RenderSettings.skybox != null)
                    InspectMaterial(RenderSettings.skybox, true, path + ":RenderSettings.skybox");
            }
            catch (Exception error)
            {
                scan.error = error.ToString();
                report.failedAssetLoads++;
            }
            finally
            {
                if (previousActive.IsValid() && previousActive.isLoaded)
                    SceneManager.SetActiveScene(previousActive);
                // Close only the scene this audit opened, without saving it.
                if (owned && scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
            }
            Note("SCENE " + path + " objects=" + scan.gameObjects + " missing=" + scan.missingComponents);
        }

        private static void ScanPrefab(string path)
        {
            var scan = new AssetScan { path = path, kind = "Prefab",
                runtimeReachable = IsRuntimeDependency(path) };
            report.prefabs.Add(scan);
            try
            {
                // Inspect the imported prefab asset directly. No Instantiate,
                // LoadPrefabContents, saved scene, or asset mutation is needed.
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                scan.loaded = prefab != null;
                if (!scan.loaded) throw new InvalidOperationException("PREFAB_NOT_LOADED");
                ScanHierarchy(prefab, scan);
            }
            catch (Exception error)
            {
                scan.error = error.ToString();
                report.failedAssetLoads++;
            }
            Note("PREFAB " + path + " objects=" + scan.gameObjects + " missing=" + scan.missingComponents +
                " runtimeReachable=" + scan.runtimeReachable);
        }

        private static void ScanHierarchy(GameObject root, AssetScan scan)
        {
            foreach (Transform node in root.GetComponentsInChildren<Transform>(true))
            {
                GameObject item = node.gameObject;
                scan.gameObjects++;
                report.scannedGameObjects++;
                bool editorOnly = InEditorOnlySubtree(node);
                bool runtime = scan.runtimeReachable && !editorOnly;
                int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(item);
                if (missing > 0)
                {
                    scan.missingComponents += missing;
                    if (runtime) { scan.runtimeMissingComponents += missing; report.runtimeMissingComponents += missing; }
                    else report.otherMissingComponents += missing;
                    report.missingComponents.Add(new MissingComponent
                    {
                        asset = scan.path, hierarchy = Hierarchy(node), count = missing,
                        activeSelf = item.activeSelf, activeInHierarchy = item.activeInHierarchy,
                        editorOnlySubtree = editorOnly, runtimeReachable = runtime
                    });
                }
                foreach (Renderer renderer in item.GetComponents<Renderer>())
                {
                    scan.renderers++;
                    report.scannedRenderers++;
                    materialScratch.Clear();
                    renderer.GetSharedMaterials(materialScratch);
                    for (int slot = 0; slot < materialScratch.Count; slot++)
                    {
                        Material material = materialScratch[slot];
                        if (material == null)
                        {
                            report.missingMaterials.Add(new MissingMaterial
                            {
                                asset = scan.path, hierarchy = Hierarchy(node), slot = slot, runtimeReachable = runtime
                            });
                            if (runtime) report.runtimeNullMaterialSlots++;
                            else report.otherNullMaterialSlots++;
                            continue;
                        }
                        InspectMaterial(material, runtime, scan.path + ":" + Hierarchy(node));
                    }
                }
                foreach (Terrain terrain in item.GetComponents<Terrain>())
                    if (terrain.materialTemplate != null)
                        InspectMaterial(terrain.materialTemplate, runtime,
                            scan.path + ":" + Hierarchy(node) + ":Terrain.materialTemplate");
            }
            materialScratch.Clear();
        }

        private static void InspectMaterial(Material material, bool runtime, string owner)
        {
            int id = material.GetInstanceID();
            if (inspectedMaterials.TryGetValue(id, out MaterialScan previous))
            {
                previous.runtimeReachable |= runtime;
                return;
            }
            Shader shader = material.shader;
            var result = new MaterialScan
            {
                path = AssetDatabase.GetAssetPath(material), name = material.name, firstOwner = owner,
                runtimeReachable = runtime, hasShader = shader != null,
                shader = shader != null ? shader.name : "",
                shaderPath = shader != null ? AssetDatabase.GetAssetPath(shader) : "",
                errorShader = shader != null && shader.name == "Hidden/InternalErrorShader",
                supportChecked = shader != null && report.graphicsSupportChecked
            };
            if (result.supportChecked) result.supported = shader.isSupported;
            inspectedMaterials.Add(id, result);
            report.materials.Add(result);
        }

        private static void InspectFlaggedGuidResolution()
        {
            foreach (string guid in FlaggedGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Type type = string.IsNullOrEmpty(path) ? null : AssetDatabase.GetMainAssetTypeAtPath(path);
                var row = new GuidScan
                {
                    guid = guid, resolvedPath = path, mainAssetType = type != null ? type.FullName : "",
                    runtimeDependency = !string.IsNullOrEmpty(path) && IsRuntimeDependency(path)
                };
                if (!string.IsNullOrEmpty(path))
                    foreach (var entry in sceneDependencies)
                        if (entry.Value.Contains(path)) row.enabledSceneDependencies.Add(entry.Key);
                row.enabledSceneDependencies.Sort(StringComparer.Ordinal);
                report.guids.Add(row);
            }
        }

        private static void InspectFlaggedNativeAssets()
        {
            foreach (string path in FlaggedNativeAssets)
            {
                var row = new NativeAssetScan { path = path, runtimeDependency = IsRuntimeDependency(path) };
                report.nativeAssets.Add(row);
                try
                {
                    Type type = AssetDatabase.GetMainAssetTypeAtPath(path);
                    row.mainAssetType = type != null ? type.FullName : "";
                    // Native .mat/.asset files only. Counts hidden unloadable
                    // ScriptableObject metadata without loading all texture assets.
                    row.missingScriptableObjects = AssetDatabase.GetScriptableObjectsWithMissingScriptCount(path);
                }
                catch (Exception error) { row.error = error.ToString(); }
            }
        }
    }
}
#endif
