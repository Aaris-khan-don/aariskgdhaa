#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Native compiler checks for the shared terrain grass and shrub graph.
    /// Uses actual URP passes and only keywords declared by each pass. It does
    /// not change materials, scenes, build targets or graphics settings, and
    /// does not create an Android player build or establish device performance.
    /// </summary>
    public static class AarisTerrainGrassVariantQA
    {
        private const string ShaderPath =
            "Assets/TerrainDemoScene_URP/ShaderGraphs/TerrainGrass.shadergraph";

        private sealed class PassCase
        {
            public ShaderData.Pass Pass;
            public string Label;
            public string LightMode;
            public HashSet<string> Keywords;
            public bool AlphaKeyword;
        }

        private sealed class Totals
        {
            public int Compiled;
            public int Failed;
            public int Unavailable;
            public int Warnings;
        }

        [MenuItem("Aaris/CI/Verify terrain foliage native variants")]
        public static void Run() => Verify(true, true, true);
        public static void RunDesktop() => Verify(true, false, true);
        public static void RunAndroid() => Verify(false, true, true);

        // Capture/acceptance runners can share this gate without having their
        // Editor process terminated before their remaining checks complete.
        public static void VerifyCurrentProcess() => Verify(true, true, false);

        private static void Verify(bool desktop, bool android, bool exitBatchEditor)
        {
            var report = new StringBuilder("UNITY=" + Application.unityVersion + "\n");
            report.AppendLine("UTC=" + DateTime.UtcNow.ToString("O"));
            report.AppendLine("SHADER=" + ShaderPath);
            var totals = new Totals();
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (shader == null) throw new InvalidOperationException("SHADER_MISSING");
                report.AppendLine("DEPENDENCY_HASH=" + AssetDatabase.GetAssetDependencyHash(ShaderPath));
                List<PassCase> passes = CollectPasses(shader, report);
                if (desktop) CompilePlatform(ShaderCompilerPlatform.OpenGLCore,
                    BuildTarget.StandaloneLinux64, passes, totals, report);
                if (android)
                {
                    CompilePlatform(ShaderCompilerPlatform.GLES3x,
                        BuildTarget.Android, passes, totals, report);
                    CompilePlatform(ShaderCompilerPlatform.Vulkan,
                        BuildTarget.Android, passes, totals, report);
                }
            }
            catch (Exception exception)
            {
                totals.Failed++;
                report.AppendLine("FAIL " + exception);
            }

            report.AppendLine("COMPILED=" + totals.Compiled + " FAILED=" + totals.Failed +
                " UNAVAILABLE=" + totals.Unavailable + " WARNINGS=" + totals.Warnings);
            // A missing backend, empty bytecode, or warning cannot be called a
            // clean mobile shader result. Keep each count visible in the report.
            bool passed = totals.Compiled > 0 && totals.Failed == 0 &&
                totals.Unavailable == 0 && totals.Warnings == 0;
            report.AppendLine(passed ? "AARIS_TERRAIN_FOLIAGE_VARIANTS_PASS" :
                "AARIS_TERRAIN_FOLIAGE_VARIANTS_FAIL");
            string mode = desktop && android ? "all" : (desktop ? "desktop" : "android");
            string directory = Path.Combine(Path.GetTempPath(), "aaris-terrain-foliage-variant-qa");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, mode + ".txt"), report.ToString());
            Debug.Log(report.ToString());
            if (exitBatchEditor && Application.isBatchMode) EditorApplication.Exit(passed ? 0 : 1);
            if (!exitBatchEditor && !passed)
                throw new InvalidOperationException("AARIS_TERRAIN_FOLIAGE_VARIANTS_FAIL");
        }

        private static List<PassCase> CollectPasses(Shader shader, StringBuilder report)
        {
            var passes = new List<PassCase>();
            var found = new HashSet<string>(StringComparer.Ordinal);
            ShaderData data = ShaderUtil.GetShaderData(shader);
            for (int subshaderIndex = 0; subshaderIndex < data.SubshaderCount; subshaderIndex++)
            {
                ShaderData.Subshader subshader = data.GetSubshader(subshaderIndex);
                string pipeline = subshader.FindTagValue(new ShaderTagId("RenderPipeline")).name;
                report.AppendLine("SUBSHADER_INVENTORY=" + subshaderIndex + " PIPELINE=" + pipeline +
                    " PASSES=" + subshader.PassCount);
                if (pipeline != "UniversalPipeline") continue;
                for (int passIndex = 0; passIndex < subshader.PassCount; passIndex++)
                {
                    ShaderData.Pass pass = subshader.GetPass(passIndex);
                    string mode = pass.FindTagValue(new ShaderTagId("LightMode")).name;
                    report.AppendLine("PASS_INVENTORY=" + subshaderIndex + "/" + passIndex +
                        " NAME=" + pass.Name + " LIGHT_MODE=" + mode);
                    string category = Category(mode);
                    if (category == null) continue;
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    var identifier = new PassIdentifier((uint)subshaderIndex, (uint)passIndex);
                    foreach (LocalKeyword keyword in ShaderUtil.GetPassKeywords(shader, identifier))
                        names.Add(keyword.name);
                    string label = "Subshader" + subshaderIndex + "/" + pass.Name + "/" + mode;
                    if (!names.Contains("INSTANCING_ON"))
                        throw new InvalidOperationException("INSTANCING_KEYWORD_MISSING " + label);
                    // A fixed-cutout Shader Graph can emit this as a define,
                    // not a selectable keyword. Verify that actual source and
                    // avoid inventing a keyword in its compilation request.
                    bool alphaKeyword = names.Contains("_ALPHATEST_ON");
                    bool fixedCutout = Regex.IsMatch(pass.SourceCode ?? string.Empty,
                        @"(?m)^\s*#\s*define\s+_ALPHATEST_ON(?:[ \t]+1)?[ \t]*(?://[^\r\n]*)?\r?$");
                    if (!alphaKeyword && !fixedCutout)
                        throw new InvalidOperationException("CUTOUT_NOT_DECLARED " + label);
                    passes.Add(new PassCase { Pass = pass, Label = label, LightMode = mode,
                        Keywords = names, AlphaKeyword = alphaKeyword });
                    found.Add(category);
                    report.AppendLine("PASS_DISCOVERED=" + label + " CUTOUT=" +
                        (alphaKeyword ? "keyword" : "fixed-define"));
                }
            }
            foreach (string required in new[] { "Forward", "Shadow", "Depth", "Normals" })
                if (!found.Contains(required))
                {
                    WriteSourceDiagnostics(data, report);
                    throw new InvalidOperationException("REQUIRED_PASS_MISSING " + required);
                }
            return passes;
        }

        private static void WriteSourceDiagnostics(ShaderData data, StringBuilder report)
        {
            // Preserve what Unity actually generated when an expected pass is
            // absent. These are temporary diagnostics, not replacement assets.
            string directory = Path.Combine(Path.GetTempPath(), "aaris-terrain-foliage-variant-qa", "generated");
            Directory.CreateDirectory(directory);
            for (int subshaderIndex = 0; subshaderIndex < data.SubshaderCount; subshaderIndex++)
            {
                ShaderData.Subshader subshader = data.GetSubshader(subshaderIndex);
                for (int passIndex = 0; passIndex < subshader.PassCount; passIndex++)
                {
                    ShaderData.Pass pass = subshader.GetPass(passIndex);
                    string filename = "subshader-" + subshaderIndex + "-pass-" + passIndex + ".hlsl";
                    File.WriteAllText(Path.Combine(directory, filename), pass.SourceCode ?? string.Empty);
                    report.AppendLine("SOURCE_DIAGNOSTIC=" + filename + " NAME=" + pass.Name);
                }
            }
        }

        private static string Category(string lightMode)
        {
            // Native ShaderData canonicalizes some built-in tag values: the
            // generated ShadowCaster pass reports SHADOWCASTER in Unity 6.3.
            // Retain its original spelling in the evidence, compare invariantly.
            switch (lightMode?.ToUpperInvariant())
            {
                case "UNIVERSALFORWARD":
                case "UNIVERSALFORWARDONLY": return "Forward";
                case "SHADOWCASTER": return "Shadow";
                case "DEPTHONLY": return "Depth";
                case "DEPTHNORMALS":
                case "DEPTHNORMALSONLY": return "Normals";
                default: return null;
            }
        }

        private static IEnumerable<(string label, string[] keywords)> Variants(PassCase pass)
        {
            yield return ("InstancedCutout", Array.Empty<string>());
            switch (Category(pass.LightMode))
            {
                case "Forward":
                    yield return ("MainShadow", new[] { "_MAIN_LIGHT_SHADOWS" });
                    yield return ("CascadeShadow", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE" });
                    yield return ("CascadeSoftShadow", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT" });
                    yield return ("CascadeSoftLow", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_LOW" });
                    yield return ("CascadeSoftMedium", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_MEDIUM" });
                    yield return ("CascadeSoftHigh", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_HIGH" });
                    yield return ("VertexLightsFog", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE",
                        "_ADDITIONAL_LIGHTS_VERTEX", "FOG_LINEAR" });
                    yield return ("PixelLightsFog", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE",
                        "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS", "FOG_LINEAR" });
                    break;
                case "Shadow":
                    yield return ("PunctualShadow", new[] { "_CASTING_PUNCTUAL_LIGHT_SHADOW" });
                    break;
                case "Normals":
                    yield return ("OctahedralNormals", new[] { "_GBUFFER_NORMALS_OCT" });
                    break;
            }
        }

        private static void CompilePlatform(ShaderCompilerPlatform platform, BuildTarget target,
            List<PassCase> passes, Totals totals, StringBuilder report)
        {
            bool module = BuildPipeline.IsBuildTargetSupported(BuildPipeline.GetBuildTargetGroup(target), target);
            report.AppendLine("PLATFORM=" + platform + " TARGET=" + target + " PLAYER_BUILD_SUPPORTED=" + module);
            // Native compilers may be present without a player module or SDK.
            // Attempt real bytecode, and report unavailable platforms as failures.
            foreach (PassCase pass in passes)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (variantName, requested) in Variants(pass))
                {
                    string label = platform + "/" + pass.Label + "/" + variantName;
                    var keywords = new List<string> { "INSTANCING_ON" };
                    if (pass.AlphaKeyword) keywords.Add("_ALPHATEST_ON");
                    bool declared = true;
                    foreach (string keyword in requested)
                    {
                        if (!pass.Keywords.Contains(keyword))
                        {
                            report.AppendLine("NOT_DECLARED " + label + " " + keyword);
                            declared = false;
                            break;
                        }
                        keywords.Add(keyword);
                    }
                    // Do not invent a feature combination on passes which do
                    // not declare it, or count that as a newly compiled variant.
                    if (!declared || !seen.Add(string.Join(" ", keywords))) continue;
                    try
                    {
                        // OpenGLCore, GLES3x and Vulkan compile all stages in
                        // the Vertex request. Empty bytecode is not a success.
                        ShaderData.VariantCompileInfo variant = pass.Pass.CompileVariant(
                            ShaderType.Vertex, keywords.ToArray(), platform, target);
                        bool errors = false;
                        if (variant.Messages != null)
                        {
                            foreach (ShaderMessage message in variant.Messages)
                            {
                                bool error = message.severity == ShaderCompilerMessageSeverity.Error;
                                if (error) errors = true;
                                else totals.Warnings++;
                                report.AppendLine((error ? "ERROR " : "WARNING ") + label +
                                    " " + message.file + ":" + message.line + " " + message.message);
                            }
                        }
                        bool bytecode = variant.ShaderData != null && variant.ShaderData.Length > 0;
                        if (variant.Success && bytecode && !errors)
                        {
                            totals.Compiled++;
                            report.AppendLine("PASS " + label + " bytes=" + variant.ShaderData.Length +
                                " keywords=" + string.Join(",", keywords));
                        }
                        else
                        {
                            totals.Failed++;
                            report.AppendLine("FAIL " + label + " success=" + variant.Success + " bytecode=" + bytecode);
                        }
                    }
                    catch (NotSupportedException exception)
                    {
                        totals.Unavailable++;
                        report.AppendLine("UNAVAILABLE " + label + " " + exception.Message);
                    }
                    catch (Exception exception)
                    {
                        totals.Failed++;
                        report.AppendLine("FAIL " + label + " " + exception);
                    }
                }
            }
        }
    }
}
#endif
