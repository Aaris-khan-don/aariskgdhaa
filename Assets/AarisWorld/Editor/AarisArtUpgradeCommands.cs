#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    // A private, finite set of authoring/verification commands for the persistent native Editor.
    // No command text, arbitrary reflection target or shell program is accepted from the request.
    [InitializeOnLoad]
    public static class AarisArtUpgradeCommands
    {
        const string DirectoryPath = "/tmp/aaris-world-upgrade";
        const string RequestPath = DirectoryPath + "/authoring-request.json";
        static double nextPoll;
        [Serializable] sealed class Request { public string operation, run; }
        [Serializable] sealed class ReviewStatus { public string status; }
        [Serializable] sealed class Result
        {
            public string operation, run, status, reason, unityVersion, completedUtc;
        }
        static AarisArtUpgradeCommands() { EditorApplication.update += Tick; }
        static void Tick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + 1;
            if (!File.Exists(RequestPath)) return;
            // Do not mutate a capture in progress, including the between-frame delay.
            string review = DirectoryPath + "/review-status.json";
            if (File.Exists(review))
            {
                ReviewStatus current = JsonUtility.FromJson<ReviewStatus>(File.ReadAllText(review));
                if (current != null && (current.status == "capturing" || current.status == "loading")) return;
            }
            var result = new Result { status = "failed", unityVersion = Application.unityVersion };
            try
            {
                Request request = JsonUtility.FromJson<Request>(File.ReadAllText(RequestPath));
                File.Delete(RequestPath);
                if (request == null) throw new InvalidOperationException("Missing request.");
                result.operation = request.operation; result.run = request.run;
                switch (request.operation)
                {
                    case "refresh": AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport); break;
                    case "materials": AarisArchitectureMaterials.Prepare(); break;
                    case "preview": Invoke("Aaris.MapReview.Editor.AarisBattleRoyaleHouseBaker", "Preview"); break;
                    case "apply": Invoke("Aaris.MapReview.Editor.AarisBattleRoyaleHouseBaker", "Apply"); break;
                    case "cover_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalCoverQA", "Run"); break;
                    case "traversal_qa": Invoke("Aaris.MapReview.Editor.AarisHouseTraversalQA", "Run"); break;
                    case "vault_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalVaultQA", "Run"); break;
                    case "player_motor_qa": Invoke("Aaris.MapReview.Editor.AarisPlayerHouseMotorQA", "Begin"); break;
                    case "movement_qa": Invoke("Aaris.MapReview.Editor.AarisArchitecturalMovementQA", "Run"); break;
                    case "ambient_qa": Invoke("Aaris.MapReview.Editor.AarisArchitectureAmbientVisibilityQA", "Run"); break;
                    case "bot_qa": Invoke("Aaris.MapReview.Editor.AarisBotCombatIntegrationQA", "Run"); break;
                    case "expansion_bake": Invoke("Aaris.MapReview.Editor.AarisArchitectureExpansionBaker", "Bake"); break;
                    case "occlusion_bake": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "Begin"); break;
                    case "occlusion_compare": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "Compare"); break;
                    case "occlusion_review": Invoke("Aaris.MapReview.Editor.AarisArchitectureOcclusionBaker", "RecordReviewedComparison"); break;
                    case "grounding_preview": Invoke("Aaris.MapReview.Editor.AarisArchitectureGroundingBaker", "Preview"); break;
                    case "grounding_apply": Invoke("Aaris.MapReview.Editor.AarisArchitectureGroundingBaker", "Apply"); break;
                    case "native_audit": Invoke("Aaris.MapReview.Editor.AarisArchitectureNativeAudit", "Run"); break;
                    case "terrain_backdrop_audit": Invoke("Aaris.MapReview.Editor.AarisTerrainBackdropDiagnostic", "Run"); break;
                    case "shadow_band_audit": Invoke("Aaris.MapReview.Editor.AarisTerrainBackdropDiagnostic", "RunShadowBand"); break;
                    case "partition_verify": Invoke("Aaris.MapReview.Editor.AarisDistrictWorldPartitionBatch", "Verify"); break;
                    default: throw new InvalidOperationException("Unknown authoring operation.");
                }
                // Begin is asynchronous. Its run-bound report alone can establish
                // the actual motor outcome after Play Mode and restoration.
                result.status = request.operation == "player_motor_qa" ? "started" : "completed";
            }
            catch (Exception error)
            {
                Exception cause = error is TargetInvocationException && error.InnerException != null ? error.InnerException : error;
                result.reason = cause.GetType().Name + ": " + cause.Message;
                Debug.LogError("AARIS_ART_COMMAND_FAILED: " + result.reason);
            }
            result.completedUtc = DateTime.UtcNow.ToString("o");
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(DirectoryPath + "/authoring-result.json", JsonUtility.ToJson(result, true));
        }
        static void Invoke(string typeName, string methodName)
        {
            Type type = typeof(AarisArtUpgradeCommands).Assembly.GetType(typeName);
            MethodInfo method = type == null ? null : type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
            if (method == null) throw new InvalidOperationException("Required reviewed Editor entry point is not imported: " + typeName + "." + methodName);
            method.Invoke(null, null);
        }
    }
}
#endif
