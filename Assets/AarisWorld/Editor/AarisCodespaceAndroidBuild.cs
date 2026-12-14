using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
#if UNITY_ANDROID
using System.Text.RegularExpressions;
using UnityEditor.Android;
#endif

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Unity Editor Android test APK builder.
    /// Operates on an isolated, verified snapshot of the Codespace project.
    /// Never edits the user's dirty GUI project or creates runtime helpers.
    /// </summary>
    public static class AarisCodespaceAndroidBuild
    {
        private const string MainScene =
            "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string ExpectedVersion = AarisExplorerBuild.AndroidVersionName;
        private const int ExpectedVersionCode = AarisExplorerBuild.AndroidVersionCode;
        private const string DefaultOutput = "/tmp/aaris-codespaces/android-apk";

        [Serializable] private sealed class BuildEvidence
        {
            public string status = "failed";
            public string reason = "NOT_STARTED";
            public string unityVersion;
            public string buildTarget = "Android";
            public string applicationId;
            public string signingMode;
            public string certificateSha256;
            public string applicationVersion;
            public int applicationVersionCode;
            public int targetSdk;
            public string scriptingBackend;
            public int sceneCount;
            public int terrainTiles;
            public long apkBytes;
            public int errors;
            public int warnings;
        }

        [MenuItem("Aaris/CI/Build Android test APK from saved native map")]
        public static void BuildTestApk()
        {
            string output = Environment.GetEnvironmentVariable("AARIS_APK_BASE");
            if (String.IsNullOrEmpty(output)) output = DefaultOutput;
            string apkPath = Path.Combine(output, "Build", "AarisGame.apk");
            Directory.CreateDirectory(Path.GetDirectoryName(apkPath));
            var evidence = new BuildEvidence { unityVersion = Application.unityVersion };
            try
            {
                var identity = AarisExplorerBuild.ResolveAndroidBuildIdentity(true);
                string expectedAppId = identity.ApplicationId;
                evidence.signingMode = identity.Mode;
                evidence.certificateSha256 = identity.CertificateSha256;
                if (Application.unityVersion != "6000.3.26f1")
                    throw new InvalidOperationException("EDITOR_VERSION_MISMATCH");
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                    throw new InvalidOperationException("ANDROID_NOT_ACTIVE_BEFORE_METHOD");
                if (BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android,
                                                          BuildTarget.Android) == false)
                    throw new InvalidOperationException("ANDROID_BUILD_MODULE_MISSING");

                // Unity's Embedded JDK preference does not always recognize a
                // manually-installed AndroidPlayer/OpenJDK symbolic link on Linux.
                // JDK 17, NDK r27c and the Android SDK are present and verified,
                // but AndroidExternalToolsSettings must point to their real roots
                // BEFORE BuildPipeline's prerequisite and Gradle steps.
#if UNITY_ANDROID
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string jdkRoot = Environment.GetEnvironmentVariable("AARIS_ANDROID_JDK_ROOT");
                if (String.IsNullOrWhiteSpace(jdkRoot))
                    jdkRoot = "/usr/lib/jvm/java-17-openjdk-amd64";
                string sdkRoot = Environment.GetEnvironmentVariable("AARIS_ANDROID_SDK_ROOT");
                if (String.IsNullOrWhiteSpace(sdkRoot))
                    sdkRoot = Path.Combine(home, ".local/share/aaris-android-sdk");
                string ndkRoot = Environment.GetEnvironmentVariable("AARIS_ANDROID_NDK_ROOT");
                if (String.IsNullOrWhiteSpace(ndkRoot))
                    ndkRoot = Path.Combine(sdkRoot, "ndk/27.2.12479018");

                if (!File.Exists(Path.Combine(jdkRoot, "bin/java")) ||
                    !File.Exists(Path.Combine(jdkRoot, "bin/javac")) ||
                    !File.Exists(Path.Combine(jdkRoot, "release")))
                    throw new InvalidOperationException("ANDROID_JDK17_NOT_INSTALLED_OR_INCOMPLETE");
                if (!File.Exists(Path.Combine(sdkRoot, "platform-tools/adb")) ||
                    !Directory.Exists(Path.Combine(sdkRoot, "platforms/android-33")) ||
                    !Directory.Exists(Path.Combine(sdkRoot, "platforms/android-35")) ||
                    !Directory.Exists(Path.Combine(sdkRoot, "build-tools/36.0.0")))
                    throw new InvalidOperationException("ANDROID_SDK_PLATFORM_OR_TOOLS_MISSING");
                if (!File.Exists(Path.Combine(ndkRoot, "source.properties")))
                    throw new InvalidOperationException("ANDROID_NDK_R27C_MISSING");
                AndroidExternalToolsSettings.jdkRootPath = jdkRoot;
                AndroidExternalToolsSettings.sdkRootPath = sdkRoot;
                AndroidExternalToolsSettings.ndkRootPath = ndkRoot;
                if (AndroidExternalToolsSettings.jdkRootPath != jdkRoot ||
                    AndroidExternalToolsSettings.sdkRootPath != sdkRoot ||
                    AndroidExternalToolsSettings.ndkRootPath != ndkRoot)
                    throw new InvalidOperationException("ANDROID_UNITY_EXTERNAL_TOOLS_PATH_REJECTED");
                Debug.Log("AARIS_ANDROID_TOOLS_EXPLICIT_JDK17_SDK_NDKR27C_VERIFIED");
#else
                throw new InvalidOperationException("ANDROID_EDITOR_SCRIPT_SYMBOL_MISSING");
#endif

                // Build *all* authored Unity additive scenes. A single
                // TerrainDemoScene-only APK hides detailed structures forever,
                // even though the Editor has their chunks and physics proxies.
                var enabled = AarisExplorerBuild.VerifiedBuildScenes();
                evidence.sceneCount = enabled.Length;
                if (enabled.Length < 3 || enabled[0] != AarisMatchLoading.LaunchScenePath ||
                    enabled[1] != MainScene)
                    throw new InvalidOperationException("ANDROID_SCENE_MANIFEST_INVALID");

                EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Single);
                Terrain[] tiles = UnityEngine.Object.FindObjectsByType<Terrain>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None);
                evidence.terrainTiles = tiles.Length;
                if (tiles.Length != 4 || tiles.Any(t => t.terrainData == null))
                    throw new InvalidOperationException("NATIVE_FOUR_TERRAIN_TILES_MISSING");

                // Catch missing terrain paint/shader references BEFORE the
                // headless Android build. Do not replace the authored terrain
                // material, alter instancing, disable any tile, or modify LFS
                // TerrainData: all four surfaces must remain renderable.
                const string terrainMaterialPath =
                    "Assets/TerrainDemoScene_URP/Terrain/Materials/TerrainLit.mat";
                Material nativeTerrainPaint =
                    AssetDatabase.LoadAssetAtPath<Material>(terrainMaterialPath);
                if (nativeTerrainPaint == null || nativeTerrainPaint.shader == null ||
                    nativeTerrainPaint.shader.name != "Universal Render Pipeline/Terrain/Lit" ||
                    !nativeTerrainPaint.shader.isSupported)
                    throw new InvalidOperationException("ANDROID_TERRAIN_LIT_MATERIAL_INVALID");

                foreach (Terrain tile in tiles)
                {
                    if (!tile.drawHeightmap)
                        throw new InvalidOperationException("ANDROID_TERRAIN_HEIGHTMAP_HIDDEN");
                    TerrainData data = tile.terrainData;
                    if (data.terrainLayers == null || data.terrainLayers.Length == 0 ||
                        data.alphamapTextureCount == 0)
                        throw new InvalidOperationException("ANDROID_TERRAIN_PAINT_LAYERS_MISSING");
                    if (tile.materialTemplate != null &&
                        (tile.materialTemplate.shader == null ||
                         !tile.materialTemplate.shader.isSupported))
                        throw new InvalidOperationException("ANDROID_TERRAIN_TILE_SHADER_UNSUPPORTED");
                }
                Debug.Log("AARIS_TERRAIN_ANDROID_PREFLIGHT_FOUR_PAINTED_TILES_READY");

                // The shell pins a private test signer before Unity starts.
                // Isolated tests use a certificate-derived app ID; existing
                // app builds require the explicitly expected existing signer.
                EditorUserBuildSettings.buildAppBundle = false;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
                // Unity's imported PlayerSettings may retain stale values from a
                // previous isolated Library import. Explicitly enforce the
                // reviewed native Android identity before BuildPipeline.
                // These settings apply to the isolated build snapshot.
                AarisExplorerBuild.ConfigureAndroidIdentity(identity);
                PlayerSettings.bundleVersion = ExpectedVersion;
                PlayerSettings.Android.bundleVersionCode = ExpectedVersionCode;
                PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
                PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel33;
                if (PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android) !=
                        expectedAppId ||
                    PlayerSettings.Android.bundleVersionCode != ExpectedVersionCode ||
                    PlayerSettings.Android.targetSdkVersion != AndroidSdkVersions.AndroidApiLevel33)
                    throw new InvalidOperationException("ANDROID_RELEASE_SETTINGS_NOT_APPLIED");
                PlayerSettings.Android.targetArchitectures = AarisExplorerBuild.AndroidArchitectures;
                PlayerSettings.Android.buildApkPerCpuArchitecture = false;
                PlayerSettings.Android.splitApplicationBinary = false;
                PlayerSettings.Android.preferredInstallLocation = AndroidPreferredInstallLocation.ForceInternal;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android,
                                                   ScriptingImplementation.IL2CPP);
                evidence.scriptingBackend = "IL2CPP";
                evidence.applicationId = PlayerSettings.GetApplicationIdentifier(
                    NamedBuildTarget.Android);
                if (String.IsNullOrEmpty(evidence.applicationId))
                    throw new InvalidOperationException("ANDROID_APPLICATION_ID_MISSING");
                // Validate BEFORE BuildPipeline and again AFTER all preprocessors.
                // AarisExplorerBuild implements IPreprocessBuildWithReport; its
                // Configure() previously overwrote the game manifest with the
                // legacy v6 map explorer ID during BuildPipeline.BuildPlayer.
                if (evidence.applicationId != expectedAppId ||
                    PlayerSettings.bundleVersion != ExpectedVersion ||
                    PlayerSettings.Android.bundleVersionCode != ExpectedVersionCode ||
                    PlayerSettings.Android.targetSdkVersion != AndroidSdkVersions.AndroidApiLevel33)
                    throw new InvalidOperationException("ANDROID_GAME_IDENTITY_PREBUILD_MISMATCH");


                Debug.Log("AARIS_ANDROID_NATIVE_SCENE_PREFLIGHT_READY");
                AarisExplorerBuild.AssertAndroidBuildIdentity(identity);
                var request = new BuildPlayerOptions {
                    scenes = enabled,
                    locationPathName = apkPath,
                    target = BuildTarget.Android,
                    options = BuildOptions.None
                };
                BuildReport report = AarisExplorerBuild.BuildValidatedPlayer(request);
                if (report == null || report.summary.result != BuildResult.Succeeded)
                {
                    evidence.errors = report != null ? report.summary.totalErrors : 1;
                    evidence.warnings = report != null ? report.summary.totalWarnings : 0;
                    throw new InvalidOperationException("ANDROID_BUILD_PIPELINE_FAILED");
                }
                evidence.errors = report.summary.totalErrors;
                evidence.warnings = report.summary.totalWarnings;
                evidence.applicationId = PlayerSettings.GetApplicationIdentifier(
                    NamedBuildTarget.Android);
                evidence.applicationVersion = PlayerSettings.bundleVersion;
                evidence.applicationVersionCode = PlayerSettings.Android.bundleVersionCode;
                evidence.targetSdk = (int)PlayerSettings.Android.targetSdkVersion;
                if (evidence.applicationId != expectedAppId ||
                    evidence.applicationVersion != ExpectedVersion ||
                    evidence.applicationVersionCode != ExpectedVersionCode ||
                    PlayerSettings.Android.targetSdkVersion != AndroidSdkVersions.AndroidApiLevel33)
                    throw new InvalidOperationException("ANDROID_GAME_IDENTITY_POSTBUILD_MISMATCH");
                AarisExplorerBuild.AssertAndroidBuildIdentity(identity);
                if (PlayerSettings.Android.targetArchitectures != AarisExplorerBuild.AndroidArchitectures ||
                    PlayerSettings.Android.buildApkPerCpuArchitecture ||
                    PlayerSettings.Android.splitApplicationBinary ||
                    PlayerSettings.Android.preferredInstallLocation != AndroidPreferredInstallLocation.ForceInternal)
                    throw new InvalidOperationException("ANDROID_UNIVERSAL_APK_SETTINGS_CHANGED");
                FileInfo apk = new FileInfo(apkPath);
                if (!apk.Exists || apk.Length < 100000)
                    throw new InvalidOperationException("ANDROID_APK_FILE_INVALID");
                evidence.apkBytes = apk.Length;
                evidence.status = "passed";
                evidence.reason = "NATIVE_ANDROID_APK_BUILD_SUCCEEDED";
                Debug.Log("AARIS_ANDROID_APK_NATIVE_BUILD_PASSED");
            }
            catch (Exception e)
            {
                evidence.reason = e is InvalidOperationException ?
                    e.Message : e.GetType().Name;
                Debug.LogError("AARIS_ANDROID_APK_NATIVE_BUILD_FAILED:" + evidence.reason);
                throw;
            }
            finally
            {
                File.WriteAllText(Path.Combine(output, "build-report.json"),
                                  JsonUtility.ToJson(evidence, true));
            }
        }
    }

#if UNITY_ANDROID
    // Android's compile SDK and manifest target SDK are independent. The
    // isolated build can compile with the installed platform without changing the app target.
    public sealed class AarisBundledCompileSdk : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => int.MaxValue;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("AARIS_APK_BASE")))
                ConfigureApkPackaging(path);
            if (Environment.GetEnvironmentVariable("AARIS_ANDROID_COMPILE_SDK") != "34") return;
            string launcher = Path.Combine(Path.GetDirectoryName(path), "launcher", "build.gradle");
            string library = Path.Combine(path, "build.gradle");
            foreach (string gradle in new[] { launcher, library })
            {
                string text = File.ReadAllText(gradle);
                const string compile = @"(?m)^([ \t]*compileSdk[ \t]+)(?:33|34)([ \t]*\r?)$";
                const string target = @"(?m)^[ \t]*targetSdk[ \t]+33[ \t]*\r?$";
                if (Regex.Matches(text, compile).Count != 1 || !Regex.IsMatch(text, target))
                    throw new BuildFailedException("AARIS_ANDROID_GENERATED_SDK_SETTINGS_UNEXPECTED");
                string updated = Regex.Replace(text, compile, match =>
                    match.Groups[1].Value + "34" + match.Groups[2].Value);
                if (updated != text) File.WriteAllText(gradle, updated);
            }
            Debug.Log("AARIS_ANDROID_COMPILE_SDK_34_TARGET_SDK_33");
        }

        // Generated Gradle files can be reused by Unity. Require one known
        // setting, accept the final form on a second pass, and never log
        // the signing block or replace Unity's selected key.
        private static void SetOnce(string file, string pattern, string replacement)
        {
            string text = File.ReadAllText(file);
            if (Regex.Matches(text, pattern).Count != 1)
                throw new BuildFailedException("AARIS_ANDROID_UNEXPECTED_TEMPLATE_" + Path.GetFileName(file));
            string updated = Regex.Replace(text, pattern, replacement);
            if (updated != text) File.WriteAllText(file, updated);
        }

        internal static void ConfigureApkPackaging(string unityLibrary)
        {
            string launcher = Path.Combine(Path.GetDirectoryName(unityLibrary), "launcher", "build.gradle");
            // AGP 9 stores page-aligned libraries in the APK for direct loading.
            foreach (string file in new[] { launcher, Path.Combine(unityLibrary, "build.gradle") })
                SetOnce(file, @"(?m)^([ \t]*useLegacyPackaging[ \t]+)(?:true|false)([ \t]*\r?)$", "$1false$2");
            SetOnce(Path.Combine(unityLibrary, "src", "main", "AndroidManifest.xml"),
                @"android:extractNativeLibs=""(?:true|false)""", @"android:extractNativeLibs=""false""");

            // Sign once in Gradle. Include the JAR signature for older
            // package readers as well as Android's whole-APK signatures.
            SetOnce(launcher, @"(signingConfigs\s*\{\s*release\s*\{)(?:\s+enableV[1-4]Signing\s*=\s*(?:true|false))*",
                "$1\n            enableV1Signing = true\n            enableV2Signing = true" +
                "\n            enableV3Signing = true\n            enableV4Signing = false");
            Debug.Log("AARIS_ANDROID_DIRECT_NATIVE_LIBS_SIGNING_CONFIGURED");
        }
    }
#endif
}

