#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    public static class AarisMobileWorldAudit
    {
        private const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";

        public static void Run()
        {
            Scene bootstrap = EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Single);
            var fallbacks = UnityEngine.Object.FindObjectsByType<AarisChunkFallbackVisibility>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);
            var pending = new HashSet<string>(StringComparer.Ordinal);
            foreach (AarisChunkFallbackVisibility fallback in fallbacks)
            {
                var data = new SerializedObject(fallback);
                string path = data.FindProperty("chunkScenePath").stringValue;
                string name = data.FindProperty("stagedVisualName").stringValue;
                Require(!string.IsNullOrEmpty(name) && pending.Add(path + "/" + name),
                    "Missing or duplicate detail binding " + path + "/" + name);
            }

            int cells = 0, roots = 0;
            foreach (EditorBuildSettingsScene entry in EditorBuildSettings.scenes)
            {
                if (!entry.enabled || !entry.path.StartsWith("Assets/AarisWorld/Scenes/Chunks/", StringComparison.Ordinal)) continue;
                Scene detail = EditorSceneManager.OpenScene(entry.path, OpenSceneMode.Additive);
                GameObject[] authored = detail.GetRootGameObjects();
                AarisChunkVisualStage stage = authored.Select(r => r.GetComponent<AarisChunkVisualStage>())
                    .SingleOrDefault(s => s != null);
                Require(stage != null && stage.gameObject.activeSelf, "Missing stage " + entry.path);
                var data = new SerializedObject(stage);
                SerializedProperty slots = data.FindProperty("visualRoots");
                Require(slots.arraySize == authored.Length - 1, "Incomplete stage " + entry.path);
                for (int i = 0; i < slots.arraySize; i++)
                {
                    GameObject visual = slots.GetArrayElementAtIndex(i).objectReferenceValue as GameObject;
                    Require(visual != null && visual.scene == detail && visual.transform.parent == null &&
                        !visual.activeSelf && visual.GetComponent<LODGroup>() != null &&
                        visual.GetComponentsInChildren<Collider>(true).Length == 0,
                        "Invalid passive detail " + entry.path + " slot " + i);
                    Require(pending.Remove(entry.path + "/" + visual.name), "No pending fallback " + visual.name);
                    roots++;
                }
                EditorSceneManager.CloseScene(detail, true);
                cells++;
            }
            Require(cells > 0 && roots > 0 && pending.Count == 0, "Unmatched stage or silhouette count.");
            Require(bootstrap.IsValid() && bootstrap.isLoaded, "Bootstrap unloaded during audit.");

            int shaders = 0, shaderErrors = 0;
            var set = new HashSet<Shader>();
            foreach (string guid in AssetDatabase.FindAssets("t:Shader", new[] { "Assets" }))
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
                if (shader == null || !set.Add(shader)) continue;
                shaders++;
                if (!ShaderUtil.ShaderHasError(shader)) continue;
                shaderErrors++;
                Debug.LogError("AARIS_MOBILE_AUDIT_SHADER_ERROR " + shader.name);
            }
            Debug.Log($"AARIS_MOBILE_WORLD_AUDIT cells={cells} staged_visuals={roots} " +
                $"project_shaders={shaders} shader_errors={shaderErrors}");
            Require(shaders > 0 && shaderErrors == 0, "Imported project shader errors.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
