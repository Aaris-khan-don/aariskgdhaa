#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Finite batch Play Mode reproduction of vehicle import/material-readiness ordering.</summary>
    [InitializeOnLoad]
    public static class AarisVehicleMaterialWarmupQA
    {
        const string Session = "Aaris.VehicleMaterialWarmupQA.";
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type WorldType = typeof(AarisVehicleWorld);
        static readonly Type RecordType = WorldType.Assembly.GetType("Aaris.MapReview.AarisVehicleRecord", true);
        static readonly Type PointType = WorldType.Assembly.GetType("Aaris.MapReview.AarisVehiclePoint", true);
        static readonly Type CatalogType = WorldType.Assembly.GetType("Aaris.MapReview.AarisVehicleTypesFile", true);
        static readonly MethodInfo Setup = WorldType.GetMethod("Setup", All, null, Type.EmptyTypes, null);
        static readonly MethodInfo Build = WorldType.GetMethod("Build", All);
        static readonly MethodInfo Ensure = WorldType.GetMethod("EnsureAuthoredMaterialsReady", All);
        static readonly string[] Fleet = { "Hatchback", "SUV", "GT", "Utility" };
        static Evidence report;
        static string directory, mode;
        static IEnumerator sequence;
        static AarisVehicleWorld world;
        static GameObject floor;
        static int lastFrame = -1, originalTargetRate;
        static float originalTimeScale;
        static SimulationMode originalPhysicsMode;
        static double deadline;
        static bool finishing, cpuTraceEnabled;
        static ProfilerRecorder conversionRecorder;
        static byte[] allocationCalibration;
        static readonly Dictionary<Material, SourceState> sourceSnapshots = new Dictionary<Material, SourceState>();
        static readonly Dictionary<string, string> sourceFileHashes = new Dictionary<string, string>(StringComparer.Ordinal);

        [Serializable] sealed class Evidence
        {
            public string result = "RUNNING", mode, unity, graphicsApi, runtimeSha256, startedUtc, finishedUtc;
            public string scope = "Real Linux Editor Play Mode, real catalogue and authored imported vehicle assets. " +
                "Setup/resource loading is outside measurements. Commit/import-resolved and legacy/new preparation use production private methods. " +
                "Cold means an empty factory conversion cache; imported files and OS caches may already be resident. " +
                "Source assets first undergo a load-only Editor validation control, with no vehicle world component, before strict serialized baselines and timed factory calls. " +
                "Build timings are synchronous invocation wall time; thread allocation includes fixed reflection boxing overhead. " +
                "Preparation wait is elapsed wall time across frames, not CPU time. No GPU, Android device, FPS, full world or player-build claim.";
            public string markerScope = "VehicleMaterialPrepare measures individual conversion calls only; excludes renderer/slot scans, scheduling and native driver first draw.";
            public string allocationScope = "GC.GetAllocatedBytesForCurrentThread must detect a retained 4096-byte array. " +
                "When calibration fails, allocatedBytes=-1 means unavailable; it does not mean zero allocations.";
            public bool playModeEntered, candidateApiPresent, sourceMaterialsUnchanged, sourceMaterialsSurvivedTeardown, settingsRestored;
            public bool allocationCounterAvailable, sourceFilesUnchanged, playModeExitObserved;
            public long allocationCalibrationBytes;
            public int sourceMaterialCount;
            public string importControlScope = "Load real assets without a vehicle world, snapshot full native serialization, yield two Editor frames, " +
                "record every change, then yield two more frames and require exact stabilization. Only after this control may a world/Build run. " +
                "The stabilized full serialization, all shader properties and asset/meta hashes must remain unchanged through production preparation/build/teardown.";
            public int completedFleet, reproducedRaces, nativeErrors;
            public List<Case> cases = new List<Case>();
            public List<string> errors = new List<string>();
            public List<SourceChange> changedSourceMaterials = new List<SourceChange>();
            public List<SourceChange> importControlChanges = new List<SourceChange>();
        }
        [Serializable] sealed class Case
        {
            public string id, scenario, result = "RUNNING", requestedBody, actualBody, actualWheels, error;
            public bool legacyWarmupScheduled, firstReady, pendingBuildRefused, noBuildConversion, sourceOwnershipSafe;
            public bool lowMemoryCallbackExercised, disableResumeExercised;
            public float lowMemoryCooldownSeconds;
            public int framesWaiting, preparedCacheEntries, markerFrames;
            public int loadOnlyControlMaterialCount, loadOnlyControlChanges;
            public bool loadOnlyControlStable, noWorldDuringImportControl;
            public double preparationWaitMs, conversionCpuTotalMs, conversionCpuMaxFrameMs;
            public bool conversionMarkerAvailable;
            public Measurement firstAttempt, coldBuild, cacheWarmBuild;
        }
        [Serializable] sealed class Measurement
        {
            public bool built;
            public bool allocationCounterAvailable;
            public double elapsedMs;
            public double[] buildStageMs;
            public long allocatedBytes;
            public int convertedEntriesBefore, convertedEntriesAfter, convertedEntriesDelta;
            public int nativeMaterialsBefore, nativeMaterialsAfter, nativeMaterialDelta;
        }
        sealed class SourceState
        {
            internal string name, path, serialized, afterObservation, properties, sourceHash, metaHash;
            internal int instance;
        }
        [Serializable] sealed class SourceChange
        {
            public string name, path, beforeSerializedFile, afterSerializedFile, beforePropertiesFile, afterPropertiesFile;
            public string sourceHashBefore, sourceHashAfter, metaHashBefore, metaHashAfter;
            public string observedChangeStage;
            public int instance;
            public bool serializedChanged, propertiesChanged, sourceFileChanged, metaFileChanged, survived;
        }
        [Serializable] sealed class PropertyState
        {
            public string shader, shaderPath;
            public int renderQueue, globalIlluminationFlags;
            public bool instancing, doubleSidedGI;
            public string[] keywords;
            public List<PropertyValue> properties = new List<PropertyValue>();
        }
        [Serializable] sealed class PropertyValue
        {
            public string name, type, texturePath, textureName;
            public float scalar;
            public Vector4 vector;
            public Color color;
            public Vector2 offset, scale;
        }
        sealed class LegacyRun { internal bool done; }

        static AarisVehicleMaterialWarmupQA()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorApplication.update += Tick;
            Application.logMessageReceived += Log;
        }

        public static void Run()
        {
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "IDLE_BATCH_EDITOR_REQUIRED");
            string requested = Environment.GetEnvironmentVariable("AARIS_VEHICLE_MATERIAL_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(requested), "EXPLICIT_TMP_OUTPUT_REQUIRED");
            requested = Path.GetFullPath(requested);
            Need(requested.StartsWith("/tmp/", StringComparison.Ordinal), "TMP_OUTPUT_REQUIRED");
            string requestedMode = Environment.GetEnvironmentVariable("AARIS_VEHICLE_MATERIAL_QA_MODE") ?? "candidate";
            Need(requestedMode == "baseline" || requestedMode == "candidate", "INVALID_QA_MODE");
            Need((Ensure != null) == (requestedMode == "candidate"), "MODE_MUST_MATCH_RUNTIME_API");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                Need(!SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE_PRESERVED");
            Directory.CreateDirectory(requested);
            SessionState.SetString(Session + "directory", requested);
            SessionState.SetString(Session + "mode", requestedMode);
            SessionState.SetBool(Session + "active", true);
            SessionState.SetBool(Session + "finished", false);
            SessionState.SetInt(Session + "runtimeErrors", 0);
            SessionState.SetInt(Session + "exit", 1);
            SessionState.EraseString(Session + "firstRuntimeError");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorApplication.EnterPlaymode();
        }

        static void OnPlayMode(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(Session + "active", false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                directory = SessionState.GetString(Session + "directory", "");
                mode = SessionState.GetString(Session + "mode", "");
                report = new Evidence { mode = mode, unity = Application.unityVersion,
                    graphicsApi = SystemInfo.graphicsDeviceType.ToString(), playModeEntered = Application.isPlaying,
                    candidateApiPresent = Ensure != null, startedUtc = DateTime.UtcNow.ToString("O"),
                    nativeErrors = SessionState.GetInt(Session + "runtimeErrors", 0),
                    runtimeSha256 = Hash(File.ReadAllBytes("Assets/AarisWorld/Scripts/AarisVehicleWorld.cs")) };
                originalPhysicsMode = Physics.simulationMode;
                originalTargetRate = Application.targetFrameRate;
                originalTimeScale = Time.timeScale;
                Physics.simulationMode = SimulationMode.Script;
                Application.targetFrameRate = 60;
                Time.timeScale = 1f;
                sourceSnapshots.Clear(); sourceFileHashes.Clear();
                // Some Unity Mono profiles expose this API but return a constant zero.
                // Calibrate an observable retained allocation before claiming byte counts.
                long allocationBefore = GC.GetAllocatedBytesForCurrentThread();
                allocationCalibration = new byte[4096]; allocationCalibration[0] = 1;
                report.allocationCalibrationBytes = GC.GetAllocatedBytesForCurrentThread() - allocationBefore;
                report.allocationCounterAvailable = report.allocationCalibrationBytes >= allocationCalibration.Length;
                deadline = EditorApplication.timeSinceStartup + 480;
                cpuTraceEnabled = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AARIS_CPU_TRACE_DIR"));
                try
                {
                    AarisCpuFrameTrace.BeginIfRequested("vehicle-material-warmup");
                    sequence = Execute(); finishing = false; lastFrame = -1;
                    Save();
                }
                catch (Exception ex)
                {
                    report.errors.Add(ex.GetBaseException().ToString());
                    Finish(false);
                }
            }
            else if (state == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(Session + "finished", false))
            {
                int exit = FinalizeAfterPlayModeExit();
                SessionState.SetBool(Session + "active", false);
                SessionState.SetBool(Session + "finished", false);
                Application.logMessageReceived -= Log;
                EditorApplication.Exit(exit);
            }
        }

        static void Tick()
        {
            if (sequence == null || finishing || !Application.isPlaying || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            try
            {
                Need(EditorApplication.timeSinceStartup < deadline, "QA_TIMEOUT");
                Need(report.nativeErrors == 0, "NATIVE_RUNTIME_ERROR");
                if (!sequence.MoveNext()) Finish(true);
            }
            catch (Exception ex)
            {
                report.errors.Add(ex.GetBaseException().ToString());
                if (report.cases.Count > 0)
                {
                    Case item = report.cases[report.cases.Count - 1];
                    item.result = "FAIL"; item.error = ex.GetBaseException().Message;
                }
                Finish(false);
            }
        }

        static IEnumerator Execute()
        {
            floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Material QA native ground";
            floor.transform.position = new Vector3(0, -.1f, 0);
            floor.transform.localScale = new Vector3(40, .2f, 40);
            Physics.SyncTransforms();
            yield return null;
            foreach (string id in Fleet)
            {
                IEnumerator test = RunCase(id, "cold-and-cache-warm");
                while (test.MoveNext()) yield return test.Current;
                report.completedFleet++; Save();
            }
            if (cpuTraceEnabled)
            {
                // All four cold/cache-warm pairs and their teardown frames are
                // complete. Stop before lifecycle/cooldown work can evict the
                // first Build from native history; all functional cases still run.
                AarisCpuFrameTrace.MarkPhase("fleet-capture-complete");
                bool captured = AarisCpuFrameTrace.Finish();
                cpuTraceEnabled = false;
                Need(captured, "CPU_TRACE_UNAVAILABLE_OR_RESTORATION_FAILED_BEFORE_LIFECYCLE");
            }
            if (mode == "candidate")
            {
                foreach (string scenario in new[] { "disable-resume", "low-memory-required-preparation" })
                {
                    IEnumerator test = RunCase("Hatchback", scenario);
                    while (test.MoveNext()) yield return test.Current;
                    Save();
                }
            }
            Need(report.completedFleet == Fleet.Length, "INCOMPLETE_FLEET");
            if (mode == "baseline") Need(report.reproducedRaces > 0, "BASELINE_RACE_NOT_REPRODUCED");
            CompareSourceMaterials();
            Need(report.sourceMaterialsUnchanged && report.sourceMaterialsSurvivedTeardown && report.sourceFilesUnchanged,
                "IMPORTED_SOURCE_MATERIAL_CHANGED_OR_DESTROYED");
        }

        static IEnumerator RunCase(string id, string scenario)
        {
            var item = new Case { id = id, scenario = scenario };
            TracePhase(item, "import-control");
            report.cases.Add(item); Save();
            item.noWorldDuringImportControl = Object.FindObjectsByType<AarisVehicleWorld>(FindObjectsSortMode.None).Length == 0;
            Need(item.noWorldDuringImportControl, "IMPORT_CONTROL_REQUIRES_NO_VEHICLE_WORLD");
            TextAsset catalog = Resources.Load<TextAsset>("AarisVehicles/vehicle_catalog");
            Need(catalog != null, "REAL_CATALOG_MISSING");
            Array declaredTypes = (Array)Read(JsonUtility.FromJson(catalog.text, CatalogType), "vehicles");
            object declaredType = null;
            foreach (object candidate in declaredTypes) if ((string)Read(candidate, "id") == id) declaredType = candidate;
            Need(declaredType != null, "FLEET_ID_MISSING");
            item.requestedBody = (string)Read(declaredType, "authoredModelResource");
            Need(!string.IsNullOrEmpty(item.requestedBody), "AUTHORED_BODY_PATH_MISSING");
            ResourceRequest request = Resources.LoadAsync<GameObject>(item.requestedBody);
            while (!request.isDone) yield return null;
            GameObject source = request.asset as GameObject;
            Need(source != null, "AUTHORED_BODY_MISSING");
            string wheelPath = (string)Read(declaredType, "authoredWheelResource");
            GameObject separateWheel = null;
            if (!string.IsNullOrEmpty(wheelPath))
            {
                ResourceRequest wheelRequest = Resources.LoadAsync<GameObject>(wheelPath);
                while (!wheelRequest.isDone) yield return null;
                separateWheel = wheelRequest.asset as GameObject;
                Need(separateWheel != null, "AUTHORED_WHEEL_MISSING");
            }
            var loadedSources = new HashSet<Material>();
            CollectSourceMaterials(source, loadedSources);
            if (separateWheel != null && separateWheel != source) CollectSourceMaterials(separateWheel, loadedSources);
            var initial = new Dictionary<Material, SourceState>();
            foreach (Material material in loadedSources) initial.Add(material, CaptureSource(material, sourceFileHashes));
            item.loadOnlyControlMaterialCount = initial.Count;
            // URP's native Editor validation can synchronize obsolete fields/pass state
            // after resource load. Observe it without any factory, conversion or Build.
            yield return null; yield return null;
            var settled = new Dictionary<Material, SourceState>();
            var settledHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in initial)
            {
                Need(pair.Key != null, "IMPORT_CONTROL_SOURCE_DESTROYED");
                SourceState after = CaptureSource(pair.Key, settledHashes); settled.Add(pair.Key, after);
                Need(after.serialized == after.afterObservation, "IMPORT_PROPERTY_INSPECTION_NOT_STABLE");
                SourceChange change = DescribeSourceChange(pair.Value, after);
                change.observedChangeStage = pair.Value.serialized != pair.Value.afterObservation
                    ? "load-only-property-inspection" : "load-only-two-editor-frames";
                if (change.serializedChanged || change.propertiesChanged || change.sourceFileChanged || change.metaFileChanged)
                {
                    WriteSourceChange(change, pair.Value, after, "load-only-control", report.importControlChanges.Count);
                    report.importControlChanges.Add(change); item.loadOnlyControlChanges++;
                }
                Need(!change.sourceFileChanged && !change.metaFileChanged, "IMPORT_CONTROL_CHANGED_SOURCE_FILE");
            }
            Save();
            yield return null; yield return null;
            foreach (var pair in settled)
            {
                Need(pair.Key != null && EditorJsonUtility.ToJson(pair.Key, true) == pair.Value.serialized &&
                    ReadProperties(pair.Key) == pair.Value.properties &&
                    EditorJsonUtility.ToJson(pair.Key, true) == pair.Value.serialized, "IMPORT_CONTROL_DID_NOT_STABILIZE");
                if (sourceSnapshots.TryGetValue(pair.Key, out SourceState earlier))
                    Need(earlier.serialized == pair.Value.serialized && earlier.properties == pair.Value.properties,
                        "PREVIOUS_FACTORY_CHANGED_SHARED_SOURCE");
                else sourceSnapshots.Add(pair.Key, pair.Value);
            }
            item.loadOnlyControlStable = true;
            TracePhase(item, "factory-setup");
            world = new GameObject("Material QA " + id).AddComponent<AarisVehicleWorld>();
            // No player means production Update cannot spawn unrelated planned cars;
            // enabled MonoBehaviour coroutines still use the actual Play scheduler.
            Need((bool)Setup.Invoke(world, null), "REAL_FACTORY_SETUP_FAILED");
            Array types = (Array)Read(world, "vehicleTypes");
            int index = -1;
            for (int i = 0; i < types.Length; i++) if ((string)Read(types.GetValue(i), "id") == id) { index = i; break; }
            Need(index >= 0, "PRODUCTION_FLEET_ID_MISSING");
            object type = types.GetValue(index);
            Need((string)Read(type, "authoredModelResource") == item.requestedBody, "CATALOG_CHANGED_DURING_CONTROL");
            Call(world, "CommitAuthoredBody", index, source, separateWheel);
            ((bool[])Read(world, "authoredBodyResolved"))[index] = true;
            GameObject actual = ((GameObject[])Read(world, "prefabs"))[index];
            GameObject wheels = ((GameObject[])Read(world, "wheelPrefabs"))[index];
            Need(actual == source && wheels != null, "PRODUCTION_COMMIT_RETAINED_FALLBACK");
            item.actualBody = AssetDatabase.GetAssetPath(actual);
            item.actualWheels = AssetDatabase.GetAssetPath(wheels);
            yield return null;

            object record = NewRecord(type, id + "_material_qa");
            object[] buildArgs = { record, Vector3.up * .72f };
            object[] ensureArgs = { index };
            double started = EditorApplication.timeSinceStartup;
            var legacy = new LegacyRun { done = true };
            if (Ensure != null)
            {
                conversionRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts,
                    "Aaris.Streaming.VehicleMaterialPrepare", 512);
                item.firstReady = (bool)Ensure.Invoke(world, ensureArgs);
            }
            else if ((bool)Read(type, "useEmbeddedAuthoredWheels") || (bool)Read(type, "convertAuthoredBodyMaterials"))
            {
                item.legacyWarmupScheduled = true; legacy.done = false;
                world.StartCoroutine(TrackLegacy((IEnumerator)Call(world, "PrewarmBodyMaterials", index, source), legacy));
            }

            if (scenario == "disable-resume")
            {
                Need(!item.firstReady, "DISABLE_TEST_REQUIRES_PENDING_PREPARATION");
                world.enabled = false;
                yield return null;
                Need(!(bool)Ensure.Invoke(world, ensureArgs), "DISABLED_INCOMPLETE_WORLD_BECAME_READY");
                world.enabled = true; item.disableResumeExercised = true;
            }
            else if (scenario == "low-memory-required-preparation")
            {
                Call(world, "OnLowMemory");
                Write(world, "player", world.transform);
                Call(world, "Update");
                Write(world, "player", null);
                item.lowMemoryCooldownSeconds = (float)Read(world, "parkedCacheAllowedAt") - Time.unscaledTime;
                Need(item.lowMemoryCooldownSeconds >= 59f, "REAL_LOW_MEMORY_HANDLER_DID_NOT_RUN");
                item.lowMemoryCallbackExercised = true;
            }

            TracePhase(item, "first-attempt-and-material-preparation");
            item.firstAttempt = MeasureBuild(record, buildArgs);
            if (Ensure != null && !item.firstReady)
            {
                item.pendingBuildRefused = !item.firstAttempt.built && Read(record, "visible") == null;
                Need(item.pendingBuildRefused && item.firstAttempt.convertedEntriesDelta == 0,
                    "BUILD_BYPASSED_PENDING_MATERIAL_READINESS");
            }
            if (Ensure == null)
            {
                Need(item.firstAttempt.built, "BASELINE_PRODUCTION_BUILD_FAILED");
                item.coldBuild = item.firstAttempt;
                if (item.firstAttempt.convertedEntriesDelta > 0) report.reproducedRaces++;
            }
            else if (item.firstAttempt.built) item.coldBuild = item.firstAttempt;

            if (item.firstAttempt.built) DestroyBuilt(record);
            while (Ensure != null ? !(bool)Ensure.Invoke(world, ensureArgs) : !legacy.done)
            {
                item.framesWaiting++;
                Need(item.framesWaiting < 600, "MATERIAL_PREPARATION_STUCK");
                yield return null;
            }
            item.preparationWaitMs = (EditorApplication.timeSinceStartup - started) * 1000.0;
            item.preparedCacheEntries = Cache().Count;
            yield return null; // Flush the final profiler-marker frame and deferred destroyed rig.
            ReadConversionMarker(item);
            Need(((GameObject[])Read(world, "prefabs"))[index] == source, "PREPARATION_CHANGED_AUTHORED_SOURCE");
            if (item.coldBuild == null)
            {
                TracePhase(item, "cold-build");
                item.coldBuild = MeasureBuild(record, buildArgs);
                Need(item.coldBuild.built, "READY_PRODUCTION_BUILD_FAILED");
                DestroyBuilt(record);
            }
            Need(((GameObject[])Read(world, "prefabs"))[index] == source, "BUILD_SILENTLY_FELL_BACK");
            yield return null; yield return null;
            TracePhase(item, "cache-warm-build");
            item.cacheWarmBuild = MeasureBuild(record, buildArgs);
            Need(item.cacheWarmBuild.built && item.cacheWarmBuild.convertedEntriesDelta == 0,
                "CACHE_WARM_BUILD_CREATED_NEW_CONVERSIONS_OR_FAILED");
            item.noBuildConversion = item.coldBuild.convertedEntriesDelta == 0;
            if (mode == "candidate") Need(item.noBuildConversion, "READY_BUILD_CREATED_NEW_AUTHORED_MATERIALS");
            item.sourceOwnershipSafe = true;
            foreach (DictionaryEntry entry in Cache())
                if (entry.Value is Material material && (material == (Material)entry.Key || EditorUtility.IsPersistent(material)))
                    item.sourceOwnershipSafe = false;
            Need(item.sourceOwnershipSafe, "CONVERSION_CACHE_OWNS_AN_IMPORTED_MATERIAL");
            DestroyBuilt(record);
            Object.Destroy(world.gameObject); world = null;
            yield return null; yield return null;
            item.result = mode == "baseline" && !item.noBuildConversion ? "EXPECTED_RACE_REPRODUCED" : "PASS";
            Save();
        }

        static void TracePhase(Case item, string phase)
        {
            // No phase strings or profiler samples when this separate diagnostic is disabled.
            // Marker setup stays outside the unchanged MeasureBuild stopwatch/counter scope.
            if (cpuTraceEnabled) AarisCpuFrameTrace.MarkPhase(item.id + "/" + item.scenario + "/" + phase);
        }

        static Measurement MeasureBuild(object record, object[] args)
        {
            var sample = new Measurement { convertedEntriesBefore = Cache().Count,
                allocationCounterAvailable = report.allocationCounterAvailable,
                nativeMaterialsBefore = Resources.FindObjectsOfTypeAll<Material>().Length };
            long allocation = GC.GetAllocatedBytesForCurrentThread();
            long timestamp = Stopwatch.GetTimestamp();
            sample.built = (bool)Build.Invoke(world, args);
            sample.elapsedMs = (Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency;
            long measuredAllocation = GC.GetAllocatedBytesForCurrentThread() - allocation;
            sample.allocatedBytes = report.allocationCounterAvailable ? measuredAllocation : -1;
            sample.convertedEntriesAfter = Cache().Count;
            sample.convertedEntriesDelta = sample.convertedEntriesAfter - sample.convertedEntriesBefore;
            sample.nativeMaterialsAfter = Resources.FindObjectsOfTypeAll<Material>().Length;
            sample.nativeMaterialDelta = sample.nativeMaterialsAfter - sample.nativeMaterialsBefore;
            if (sample.built)
            {
                var stageField = typeof(AarisVehicleWorld).GetField("LastBuildStageMilliseconds",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (stageField != null)
                    sample.buildStageMs = (double[])((double[])stageField.GetValue(world)).Clone();
                var motor = Read(record, "visible") as AarisVehicleMotor;
                Need(motor != null && motor.GetComponentsInChildren<WheelCollider>(true).Length == 4, "BUILD_HAS_NO_REAL_FOUR_WHEEL_RIG");
                motor.enabled = false;
            }
            return sample;
        }

        static IEnumerator TrackLegacy(IEnumerator inner, LegacyRun state)
        {
            try { while (inner.MoveNext()) yield return inner.Current; }
            finally { (inner as IDisposable)?.Dispose(); state.done = true; }
        }
        static void ReadConversionMarker(Case item)
        {
            if (!conversionRecorder.Valid) { conversionRecorder.Dispose(); return; }
            conversionRecorder.Stop(); item.conversionMarkerAvailable = true;
            var values = conversionRecorder.ToArray(); item.markerFrames = values.Length;
            foreach (var value in values)
            {
                double ms = value.Value / 1000000.0;
                item.conversionCpuTotalMs += ms;
                item.conversionCpuMaxFrameMs = Math.Max(item.conversionCpuMaxFrameMs, ms);
            }
            conversionRecorder.Dispose();
        }
        static void CollectSourceMaterials(GameObject source, HashSet<Material> target)
        {
            foreach (Renderer renderer in source.GetComponentsInChildren<Renderer>(true))
                foreach (Material material in renderer.sharedMaterials)
                    if (material != null) target.Add(material);
        }
        static SourceState CaptureSource(Material material, Dictionary<string, string> fileHashes)
        {
            string path = AssetDatabase.GetAssetPath(material);
            var result = new SourceState { name = material.name, path = path, instance = material.GetInstanceID(),
                serialized = EditorJsonUtility.ToJson(material, true), properties = ReadProperties(material),
                sourceHash = SourceFileHash(path, fileHashes), metaHash = SourceFileHash(path + ".meta", fileHashes) };
            result.afterObservation = EditorJsonUtility.ToJson(material, true);
            return result;
        }
        static SourceChange DescribeSourceChange(SourceState before, SourceState after)
        {
            return new SourceChange { name = before.name, path = before.path, instance = before.instance,
                sourceHashBefore = before.sourceHash, metaHashBefore = before.metaHash,
                sourceHashAfter = after.sourceHash, metaHashAfter = after.metaHash,
                survived = after.serialized != "DESTROYED",
                serializedChanged = before.serialized != after.serialized,
                propertiesChanged = before.properties != after.properties,
                sourceFileChanged = before.sourceHash != after.sourceHash,
                metaFileChanged = before.metaHash != after.metaHash };
        }
        static void WriteSourceChange(SourceChange change, SourceState before, SourceState after, string folder, int index)
        {
            Directory.CreateDirectory(Path.Combine(directory, folder));
            string stem = folder + "/material-" + index.ToString("D3");
            change.beforeSerializedFile = stem + "-before.serialized.json";
            change.afterSerializedFile = stem + "-after.serialized.json";
            change.beforePropertiesFile = stem + "-before.properties.json";
            change.afterPropertiesFile = stem + "-after.properties.json";
            File.WriteAllText(Path.Combine(directory, change.beforeSerializedFile), before.serialized);
            File.WriteAllText(Path.Combine(directory, change.afterSerializedFile), after.serialized);
            File.WriteAllText(Path.Combine(directory, change.beforePropertiesFile), before.properties);
            File.WriteAllText(Path.Combine(directory, change.afterPropertiesFile), after.properties);
        }
        static string ReadProperties(Material material)
        {
            Shader shader = material.shader;
            var result = new PropertyState { shader = shader != null ? shader.name : "missing",
                shaderPath = AssetDatabase.GetAssetPath(shader), renderQueue = material.renderQueue,
                globalIlluminationFlags = (int)material.globalIlluminationFlags,
                instancing = material.enableInstancing, doubleSidedGI = material.doubleSidedGI,
                keywords = material.shaderKeywords };
            Array.Sort(result.keywords, StringComparer.Ordinal);
            int count = shader != null ? ShaderUtil.GetPropertyCount(shader) : 0;
            for (int i = 0; i < count; i++)
            {
                string name = ShaderUtil.GetPropertyName(shader, i);
                var type = ShaderUtil.GetPropertyType(shader, i);
                var value = new PropertyValue { name = name, type = type.ToString() };
                if (type == ShaderUtil.ShaderPropertyType.Color) value.color = material.GetColor(name);
                else if (type == ShaderUtil.ShaderPropertyType.Vector) value.vector = material.GetVector(name);
                else if (type == ShaderUtil.ShaderPropertyType.TexEnv)
                {
                    Texture texture = material.GetTexture(name);
                    value.texturePath = AssetDatabase.GetAssetPath(texture);
                    value.textureName = texture != null ? texture.name : "missing";
                    value.offset = material.GetTextureOffset(name); value.scale = material.GetTextureScale(name);
                }
                else if (value.type == "Int") value.scalar = material.GetInteger(name);
                else value.scalar = material.GetFloat(name);
                result.properties.Add(value);
            }
            return JsonUtility.ToJson(result, true);
        }
        static string SourceFileHash(string path, Dictionary<string, string> cache)
        {
            if (cache.TryGetValue(path, out string value)) return value;
            value = !string.IsNullOrEmpty(path) && File.Exists(path) ? Hash(File.ReadAllBytes(path)) : "not-a-disk-file";
            cache.Add(path, value); return value;
        }
        static void CompareSourceMaterials()
        {
            report.sourceMaterialsUnchanged = true; report.sourceMaterialsSurvivedTeardown = true;
            report.sourceFilesUnchanged = true; report.sourceMaterialCount = sourceSnapshots.Count;
            report.changedSourceMaterials.Clear();
            var finalHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in sourceSnapshots)
            {
                SourceState before = pair.Value; Material material = pair.Key;
                SourceState after = material != null ? CaptureSource(material, finalHashes) : new SourceState {
                    serialized = "DESTROYED", properties = "DESTROYED",
                    sourceHash = SourceFileHash(before.path, finalHashes), metaHash = SourceFileHash(before.path + ".meta", finalHashes) };
                SourceChange change = DescribeSourceChange(before, after);
                change.observedChangeStage = "production-prewarm-build-teardown";
                report.sourceMaterialsUnchanged &= !change.serializedChanged && !change.propertiesChanged;
                report.sourceMaterialsSurvivedTeardown &= change.survived;
                report.sourceFilesUnchanged &= !change.sourceFileChanged && !change.metaFileChanged;
                if (change.survived && !change.serializedChanged && !change.propertiesChanged &&
                    !change.sourceFileChanged && !change.metaFileChanged) continue;
                WriteSourceChange(change, before, after, "source-material-diagnostics", report.changedSourceMaterials.Count);
                report.changedSourceMaterials.Add(change);
            }
            Save();
        }
        static object NewRecord(object type, string id)
        {
            object point = Activator.CreateInstance(PointType, true);
            Write(point, "id", id);
            object record = Activator.CreateInstance(RecordType, true);
            Write(record, "point", point); Write(record, "type", type);
            Write(record, "rotation", Quaternion.identity); Write(record, "position", Vector3.up * .72f);
            return record;
        }
        static void DestroyBuilt(object record)
        {
            var motor = Read(record, "visible") as AarisVehicleMotor;
            if (motor != null) Object.Destroy(motor.gameObject);
            Write(record, "visible", null);
        }
        static IDictionary Cache() => (IDictionary)Read(world, "authoredMaterialCache");
        static object Read(object target, string field) => target.GetType().GetField(field, All).GetValue(target);
        static void Write(object target, string field, object value) => target.GetType().GetField(field, All).SetValue(target, value);
        static object Call(object target, string method, params object[] arguments) => target.GetType().GetMethod(method, All).Invoke(target, arguments);
        static void Need(bool condition, string code) { if (!condition) throw new InvalidOperationException(code); }
        static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static void Save() => File.WriteAllText(Path.Combine(directory, "vehicle-material-warmup-evidence.json"), JsonUtility.ToJson(report, true));
        static void Log(string message, string trace, LogType type)
        {
            if (!SessionState.GetBool(Session + "active", false) ||
                type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            int count = SessionState.GetInt(Session + "runtimeErrors", 0) + 1;
            SessionState.SetInt(Session + "runtimeErrors", count);
            if (count == 1) SessionState.SetString(Session + "firstRuntimeError", type + ": " + message);
            // The native teardown callback may run before this class's first
            // post-domain-reload tick, when the in-memory report is null.
            if (report == null) return;
            report.nativeErrors = count;
            if (report.errors.Count < 24) report.errors.Add(type + ": " + message);
        }

        static int FinalizeAfterPlayModeExit()
        {
            int exit = 1;
            Evidence terminal = null;
            string path = Path.Combine(SessionState.GetString(Session + "directory", ""),
                "vehicle-material-warmup-evidence.json");
            try
            {
                Need(File.Exists(path), "MATERIAL_QA_TERMINAL_EVIDENCE_MISSING");
                terminal = JsonUtility.FromJson<Evidence>(File.ReadAllText(path));
                if (terminal != null && terminal.errors == null) terminal.errors = new List<string>();
                Need(terminal != null && (terminal.mode == "baseline" || terminal.mode == "candidate") &&
                    (terminal.result == "PENDING_PLAY_MODE_EXIT" || terminal.result == "FAIL"),
                    "MATERIAL_QA_TERMINAL_EVIDENCE_INCOMPLETE");
                terminal.nativeErrors = Math.Max(terminal.nativeErrors,
                    SessionState.GetInt(Session + "runtimeErrors", 0));
                terminal.playModeExitObserved = true;
                bool passed = terminal.result == "PENDING_PLAY_MODE_EXIT" &&
                    SessionState.GetInt(Session + "exit", 1) == 0 && terminal.nativeErrors == 0;
                if (terminal.nativeErrors != 0)
                    terminal.errors.Add("RUNTIME_ERROR_THROUGH_PLAY_MODE_EXIT: " +
                        SessionState.GetString(Session + "firstRuntimeError", "see Unity log"));
                terminal.result = passed ?
                    (terminal.mode == "baseline" ? "BASELINE_RACE_REPRODUCED" : "PASS") : "FAIL";
                terminal.finishedUtc = DateTime.UtcNow.ToString("O");
                File.WriteAllText(path, JsonUtility.ToJson(terminal, true));
                exit = passed ? 0 : 1;
            }
            catch (Exception error)
            {
                // Never leave a previously saved PASS or report a zero exit
                // after a finalization failure. Evidence was provisional until
                // this method; best-effort failure serialization stays explicit.
                if (terminal == null) terminal = new Evidence();
                if (terminal.errors == null) terminal.errors = new List<string>();
                terminal.result = "FAIL";
                terminal.playModeExitObserved = true;
                terminal.errors.Add("MATERIAL_QA_FINALIZATION_FAILED: " + error.GetBaseException());
                try { File.WriteAllText(path, JsonUtility.ToJson(terminal, true)); }
                catch (Exception writeError)
                { Debug.LogError("MATERIAL_QA_FAILURE_EVIDENCE_WRITE_FAILED: " + writeError.GetBaseException()); }
                Debug.LogError("MATERIAL_QA_FINALIZATION_FAILED: " + error.GetBaseException());
            }
            return exit;
        }
        static void Finish(bool passed)
        {
            finishing = true; sequence = null;
            report.result = "FAIL";
            SessionState.SetInt(Session + "exit", 1);
            try
            {
                conversionRecorder.Dispose();
                if (world != null) { Object.Destroy(world.gameObject); world = null; }
                if (floor != null) { Object.Destroy(floor); floor = null; }
                Physics.simulationMode = originalPhysicsMode;
                Application.targetFrameRate = originalTargetRate;
                Time.timeScale = originalTimeScale;
                if (cpuTraceEnabled && !AarisCpuFrameTrace.Finish())
                {
                    report.errors.Add("CPU_TRACE_UNAVAILABLE_OR_RESTORATION_FAILED: see explicit /tmp CPU trace evidence");
                    passed = false;
                }
                report.settingsRestored = Physics.simulationMode == originalPhysicsMode &&
                    Application.targetFrameRate == originalTargetRate && Mathf.Approximately(Time.timeScale, originalTimeScale);
                report.nativeErrors = Math.Max(report.nativeErrors,
                    SessionState.GetInt(Session + "runtimeErrors", 0));
                report.result = passed && report.nativeErrors == 0 && report.settingsRestored ?
                    "PENDING_PLAY_MODE_EXIT" : "FAIL";
                Save();
                SessionState.SetInt(Session + "exit", report.result == "PENDING_PLAY_MODE_EXIT" ? 0 : 1);
            }
            catch (Exception error)
            {
                report.result = "FAIL";
                report.errors.Add("MATERIAL_QA_CLEANUP_FAILED: " + error.GetBaseException());
                SessionState.SetInt(Session + "exit", 1);
                try { Save(); }
                catch (Exception writeError)
                { Debug.LogError("MATERIAL_QA_FAILURE_EVIDENCE_WRITE_FAILED: " + writeError.GetBaseException()); }
            }
            finally
            {
                SessionState.SetBool(Session + "finished", true);
                Debug.Log("AARIS_VEHICLE_MATERIAL_QA_" + report.result + " fleet=" + report.completedFleet + " races=" + report.reproducedRaces);
                EditorApplication.ExitPlaymode();
            }
        }
    }
}
#endif
