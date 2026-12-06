#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;

namespace Aaris.MapReview.Editor
{
    /// <summary>Opt-in batch Editor CPU evidence; no runtime player code or per-frame analysis.</summary>
    public static class AarisCpuFrameTrace
    {
        const string PhasePrefix = "Aaris.QA.CpuTracePhase/";
        const string CalibrationMarker = "Aaris.QA.CpuTraceAllocationCalibration";
        const string VehicleBuildMarker = "Aaris.Streaming.VehicleBuild";
        const int MaximumBuildSummaries = 64;
        static bool active, oldDriver, oldEngine, oldEditor, oldBinary, oldCallstacks;
        static string directory, oldLog;
        static int oldMemory, oldHistory, beginUnityFrame, firstObservedFrame = -1;
        static bool[] oldAreas;
        static MethodInfo setHistory;
        static byte[] calibration;
        static Evidence evidence;

        [Serializable] sealed class Evidence
        {
            public string status = "RECORDING", reason, label, unity, graphicsApi, startedUtc, finishedUtc;
            public string scope = "Opt-in Linux Editor/development CPU profiler attribution. Native instrumented elapsed times, " +
                "not hardware CPU cycles, release-build allocation cost, Android timing or GPU timing. Profiler recording adds overhead. " +
                "Debug.Log and stack extraction remain in observed work; they are not removed to improve benchmark numbers.";
            public string busyDefinition = "PlayerLoop interval union minus intersecting exact WaitForTargetFPS intervals. " +
                "Nested samples are not summed as frame cost. Job/semaphore/GPU synchronization stalls remain included. " +
                "EditorLoop time outside PlayerLoop is reported separately, including any rendering/editor callbacks there.";
            public string gcDefinition = "GC.Alloc metadata counts sampled main-thread allocations. PlayerLoop and Editor allocations " +
                "are separated by ancestry. A retained 4096-byte array inside a named marker calibrates metadata availability. " +
                "GC Allocated In Frame is a separate native counter with a broader frame scope; neither means retained memory.";
            public string historyScope = "Raw binary stream is retained alongside a native history snapshot. Summary uses the stopped " +
                "ProfilerDriver history; first/last indices and start eviction are explicit. The final retained frame is conservatively " +
                "excluded to avoid incomplete stop-frame samples.";
            public string streamFile = "cpu-stream.raw", historyFile = "cpu-history.data", frameFile = "cpu-frames.csv";
            public long streamBytes, historyBytes, allocationCalibrationBytes;
            public int firstFrame, lastFrame, firstObservedFrame, frames, framesWithPlayerLoop, phaseTransitionFrames;
            public int mainFramesOver20ms, playerNonPacingFramesOver20ms, editorOutsidePlayerFramesOver20ms;
            public bool historyLimitOverridden, historyStartEvicted, gcMetadataCalibrated, historySaved, loadedRawStream, settingsRestored;
            public int requestedHistoryFrames = 4000;
            public List<PhaseStatistics> phases = new List<PhaseStatistics>();
            public List<HotMarker> mainThreadHotMarkers = new List<HotMarker>();
            public List<HotMarker> playerLoopHotMarkers = new List<HotMarker>();
            public List<AllocationSite> allocationSites = new List<AllocationSite>();
            public List<FrameResult> slowFrames = new List<FrameResult>();
            public int slowFrameCount;
            public string vehicleBuildDefinition = "Post-capture main-thread subtrees of exact Aaris.Streaming.VehicleBuild. " +
                "The first 64 Build samples are retained independently of slow-frame/top-marker cutoffs; omissions are counted. " +
                "Direct-child and exact Mono.JIT descendant intervals are clipped to the Build interval and unioned, " +
                "so nested marker durations are never summed as Build cost. withoutObservedMonoJitMs is a measured " +
                "remainder, not an Android prediction; absent Mono.JIT samples do not prove JIT was absent. " +
                "Top self-time descendants and direct children retain ancestry for native-initialization attribution.";
            public int vehicleBuildSamplesSeen, vehicleBuildSummariesOmitted;
            public List<VehicleBuildResult> vehicleBuilds = new List<VehicleBuildResult>();
            public List<string> notes = new List<string>();
        }
        [Serializable] sealed class Statistics
        {
            public int count;
            public double mean, p50, p95, p99, maximum;
        }
        [Serializable] sealed class PhaseStatistics
        {
            public string phase;
            public Statistics mainThreadMs, playerLoopNonPacingMs, editorOutsidePlayerLoopMs, targetFpsWaitMs;
            public Statistics sampledPlayerGcBytes, sampledMainThreadGcBytes, frameGcCounterBytes;
            public List<HotMarker> mainHotMarkers, playerHotMarkers;
            public List<AllocationSite> allocationSites;
        }
        [Serializable] sealed class HotMarker
        {
            public string marker, phase;
            public double selfMs, inclusiveMs, maximumSampleMs;
            public int samples, frames;
            [NonSerialized] public int lastFrame = -1;
        }
        [Serializable] sealed class AllocationSite
        {
            public string path, scope, phase;
            public long bytes;
            public int samples;
        }
        [Serializable] sealed class SampleResult
        {
            public string path, scope;
            public double selfMs, inclusiveMs;
        }
        [Serializable] sealed class FrameResult
        {
            public int frame, sampleCount;
            public string phase;
            public bool hasPlayerLoop, phaseTransition;
            public double mainThreadMs, playerLoopMs, playerLoopNonPacingMs, targetFpsWaitMs, editorOutsidePlayerLoopMs, synchronizationWaitMs;
            public long sampledMainThreadGcBytes, sampledPlayerGcBytes, frameGcCounterBytes = -1;
            public List<SampleResult> hottestSamples = new List<SampleResult>();
        }
        [Serializable] sealed class VehicleBuildResult
        {
            public int frame, sampleIndex, descendantSamples, directChildSamples, monoJitSamples;
            public string phase, path, scope;
            public double startMs, endMs, inclusiveMs, directChildUnionMs, exclusiveBuildMs;
            public double monoJitUnionMs, withoutObservedMonoJitMs;
            public List<string> observedJitMarkerNames = new List<string>();
            public List<SampleResult> topSelfChildren = new List<SampleResult>();
            public List<SampleResult> topDirectChildren = new List<SampleResult>();
        }
        struct Interval
        {
            internal double start, end;
            internal Interval(double a, double b) { start = a; end = b; }
        }
        struct Node
        {
            internal int parent, subtreeEnd;
            internal string name, phase;
            internal double start, end, inclusive, self;
            internal bool inPlayer, inPacing, inCalibration;
        }

        public static void BeginIfRequested(string label)
        {
            string requested = Environment.GetEnvironmentVariable("AARIS_CPU_TRACE_DIR");
            if (string.IsNullOrWhiteSpace(requested)) return;
            Need(Application.isBatchMode && Application.isPlaying, "CPU_TRACE_BATCH_PLAY_ONLY");
            Need(!active && !ProfilerDriver.enabled && !Profiler.enableBinaryLog && !ProfilerDriver.deepProfiling,
                "CPU_TRACE_REQUIRES_IDLE_NON_DEEP_PROFILER");
            directory = Path.GetFullPath(requested);
            Need(directory.StartsWith("/tmp/", StringComparison.Ordinal), "CPU_TRACE_TMP_OUTPUT_REQUIRED");
            Directory.CreateDirectory(directory);
            Need(!File.Exists(Path.Combine(directory, "cpu-stream.raw")), "CPU_TRACE_FRESH_DIRECTORY_REQUIRED");
            evidence = new Evidence { label = label, unity = Application.unityVersion,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(), startedUtc = DateTime.UtcNow.ToString("O") };
            oldDriver = ProfilerDriver.enabled; oldEngine = Profiler.enabled; oldEditor = ProfilerDriver.profileEditor;
            oldBinary = Profiler.enableBinaryLog; oldLog = Profiler.logFile; oldMemory = Profiler.maxUsedMemory;
            oldCallstacks = Profiler.enableAllocationCallstacks;
            oldAreas = new bool[Profiler.areaCount];
            for (int i = 0; i < oldAreas.Length; i++) oldAreas[i] = ProfilerDriver.IsAreaEnabled((ProfilerArea)i);
            active = true; beginUnityFrame = Time.frameCount; firstObservedFrame = -1;
            try
            {
                // The native history limit is ephemeral; never write EditorPrefs.
                Type settings = typeof(ProfilerDriver).Assembly.GetType("UnityEditor.Profiling.ProfilerUserSettings");
                PropertyInfo configuredFrames = settings?.GetProperty("frameCount", BindingFlags.Public | BindingFlags.Static);
                setHistory = typeof(ProfilerDriver).GetMethod("SetMaxFrameHistoryLength", BindingFlags.NonPublic | BindingFlags.Static);
                if (configuredFrames != null && setHistory != null)
                {
                    oldHistory = (int)configuredFrames.GetValue(null);
                    FieldInfo maximum = settings.GetField("kMaxFrameCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (maximum != null) evidence.requestedHistoryFrames = Math.Min(evidence.requestedHistoryFrames, (int)maximum.GetValue(null));
                    setHistory.Invoke(null, new object[] { evidence.requestedHistoryFrames });
                    evidence.historyLimitOverridden = true;
                }
                else evidence.notes.Add("Native history-limit API unavailable; retained window may be shorter. Raw stream still requested.");
                ProfilerDriver.ClearAllFrames();
                for (int i = 0; i < oldAreas.Length; i++)
                    ProfilerDriver.SetAreaEnabled((ProfilerArea)i, i == (int)ProfilerArea.CPU || i == (int)ProfilerArea.Memory);
                ProfilerDriver.profileEditor = true;
                Profiler.enableAllocationCallstacks = false;
                Profiler.maxUsedMemory = Math.Max(oldMemory, 128 * 1024 * 1024);
                Profiler.logFile = Path.Combine(directory, evidence.streamFile);
                Profiler.enableBinaryLog = true;
                Profiler.enabled = true; ProfilerDriver.enabled = true;
                EditorApplication.update += CalibrateAfterStartup;
                MarkPhase("warmup"); Save();
            }
            catch (Exception ex)
            {
                Restore(); active = false;
                evidence.status = "UNAVAILABLE"; evidence.reason = ex.GetBaseException().ToString();
                evidence.finishedUtc = DateTime.UtcNow.ToString("O"); Save();
                throw;
            }
        }

        // A handful of phase changes only. No callback/sorting/strings are added to steady-state Update.
        public static void MarkPhase(string phase)
        {
            if (!active) return;
            Profiler.BeginSample(PhasePrefix + phase); Profiler.EndSample();
        }

        static void CalibrateAfterStartup()
        {
            if (!active || !Application.isPlaying || Time.frameCount < beginUnityFrame + 2) return;
            EditorApplication.update -= CalibrateAfterStartup;
            firstObservedFrame = ProfilerDriver.firstFrameIndex;
            Profiler.BeginSample(CalibrationMarker);
            calibration = new byte[4096]; calibration[0] = 1;
            Profiler.EndSample();
        }

        // Call after gameplay sampling, before leaving Play Mode. All parsing and IO is post-capture.
        public static bool Finish()
        {
            if (!active) return true;
            bool valid = false;
            try
            {
                EditorApplication.update -= CalibrateAfterStartup;
                ProfilerDriver.enabled = false; Profiler.enabled = false;
                Profiler.enableBinaryLog = false; Profiler.logFile = "";
                string stream = Path.Combine(directory, evidence.streamFile);
                evidence.streamBytes = File.Exists(stream) ? new FileInfo(stream).Length : 0;
                evidence.firstFrame = ProfilerDriver.firstFrameIndex; evidence.lastFrame = ProfilerDriver.lastFrameIndex;
                if (evidence.firstFrame < 0 && evidence.streamBytes > 0)
                {
                    evidence.loadedRawStream = ProfilerDriver.LoadProfile(stream, false);
                    evidence.firstFrame = ProfilerDriver.firstFrameIndex; evidence.lastFrame = ProfilerDriver.lastFrameIndex;
                }
                evidence.firstObservedFrame = firstObservedFrame;
                evidence.historyStartEvicted = firstObservedFrame >= 0 && evidence.firstFrame > firstObservedFrame;
                Need(evidence.firstFrame >= 0 && evidence.lastFrame >= evidence.firstFrame, "CPU_TRACE_NO_NATIVE_FRAMES");
                string history = Path.Combine(directory, evidence.historyFile);
                evidence.historySaved = ProfilerDriver.SaveProfile(history);
                evidence.historyBytes = File.Exists(history) ? new FileInfo(history).Length : 0;
                Analyze();
                Need(evidence.framesWithPlayerLoop > 0, "CPU_TRACE_PLAYER_LOOP_UNAVAILABLE");
                Need(evidence.streamBytes > 0 || (evidence.historySaved && evidence.historyBytes > 0), "CPU_TRACE_BINARY_EVIDENCE_MISSING");
                evidence.status = evidence.gcMetadataCalibrated ? "CAPTURED" : "CAPTURED_GC_METADATA_UNCALIBRATED";
                valid = true;
            }
            catch (Exception ex) { evidence.status = "UNAVAILABLE"; evidence.reason = ex.GetBaseException().ToString(); }
            finally
            {
                try { Restore(); }
                catch (Exception ex) { evidence.status = "RESTORATION_FAILED"; evidence.reason = ex.ToString(); valid = false; }
                active = false; calibration = null;
                evidence.finishedUtc = DateTime.UtcNow.ToString("O"); Save();
            }
            return valid && evidence.settingsRestored;
        }

        static void Restore()
        {
            EditorApplication.update -= CalibrateAfterStartup;
            ProfilerDriver.enabled = false; Profiler.enabled = false; Profiler.enableBinaryLog = false;
            Profiler.logFile = oldLog; Profiler.enableBinaryLog = oldBinary;
            Profiler.enableAllocationCallstacks = oldCallstacks; Profiler.maxUsedMemory = oldMemory;
            if (evidence.historyLimitOverridden) setHistory.Invoke(null, new object[] { oldHistory });
            for (int i = 0; i < oldAreas.Length; i++) ProfilerDriver.SetAreaEnabled((ProfilerArea)i, oldAreas[i]);
            ProfilerDriver.profileEditor = oldEditor; Profiler.enabled = oldEngine; ProfilerDriver.enabled = oldDriver;
            evidence.settingsRestored = ProfilerDriver.enabled == oldDriver && ProfilerDriver.profileEditor == oldEditor &&
                Profiler.enabled == oldEngine &&
                Profiler.enableBinaryLog == oldBinary && Profiler.logFile == oldLog &&
                Profiler.enableAllocationCallstacks == oldCallstacks && Profiler.maxUsedMemory == oldMemory;
            for (int i = 0; i < oldAreas.Length; i++)
                evidence.settingsRestored &= ProfilerDriver.IsAreaEnabled((ProfilerArea)i) == oldAreas[i];
        }

        static void Analyze()
        {
            var frames = new List<FrameResult>();
            var names = new Dictionary<int, string>();
            var allHot = new Dictionary<string, HotMarker>(StringComparer.Ordinal);
            var playerHot = new Dictionary<string, HotMarker>(StringComparer.Ordinal);
            var allocations = new Dictionary<string, AllocationSite>(StringComparer.Ordinal);
            string phase = "unmarked";
            for (int frame = evidence.firstFrame; frame < evidence.lastFrame; frame++)
            {
                using (RawFrameDataView raw = ProfilerDriver.GetRawFrameDataView(frame, 0))
                {
                    if (!raw.valid || raw.sampleCount == 0) continue;
                    Need(raw.threadName == "Main Thread", "CPU_TRACE_THREAD_ZERO_IS_NOT_MAIN_THREAD");
                    FrameResult row = AnalyzeFrame(raw, names, allHot, playerHot, allocations, ref phase);
                    frames.Add(row);
                    if (row.hasPlayerLoop) evidence.framesWithPlayerLoop++;
                    if (row.phaseTransition) evidence.phaseTransitionFrames++;
                    if (row.mainThreadMs > 20) evidence.mainFramesOver20ms++;
                    if (row.playerLoopNonPacingMs > 20) evidence.playerNonPacingFramesOver20ms++;
                    if (row.editorOutsidePlayerLoopMs > 20) evidence.editorOutsidePlayerFramesOver20ms++;
                }
            }
            evidence.frames = frames.Count;
            evidence.gcMetadataCalibrated = evidence.allocationCalibrationBytes >= 4096;
            evidence.mainThreadHotMarkers = allHot.Values.OrderByDescending(x => x.selfMs).Take(40).ToList();
            evidence.playerLoopHotMarkers = playerHot.Values.OrderByDescending(x => x.selfMs).Take(40).ToList();
            evidence.allocationSites = allocations.Values.OrderByDescending(x => x.bytes).Take(50).ToList();
            var slow = frames.Where(x => x.playerLoopNonPacingMs > 20 || x.mainThreadMs - x.targetFpsWaitMs > 20)
                .OrderByDescending(x => Math.Max(x.playerLoopNonPacingMs, x.mainThreadMs - x.targetFpsWaitMs)).ToList();
            evidence.slowFrameCount = slow.Count; evidence.slowFrames = slow.Take(60).ToList();
            foreach (var group in frames.Where(x => !x.phaseTransition).GroupBy(x => x.phase))
                evidence.phases.Add(new PhaseStatistics { phase = group.Key,
                    mainThreadMs = Summarize(group.Select(x => x.mainThreadMs)),
                    playerLoopNonPacingMs = Summarize(group.Where(x => x.hasPlayerLoop).Select(x => x.playerLoopNonPacingMs)),
                    editorOutsidePlayerLoopMs = Summarize(group.Select(x => x.editorOutsidePlayerLoopMs)),
                    targetFpsWaitMs = Summarize(group.Select(x => x.targetFpsWaitMs)),
                    sampledPlayerGcBytes = evidence.gcMetadataCalibrated ? Summarize(group.Select(x => (double)x.sampledPlayerGcBytes)) : null,
                    sampledMainThreadGcBytes = evidence.gcMetadataCalibrated ? Summarize(group.Select(x => (double)x.sampledMainThreadGcBytes)) : null,
                    frameGcCounterBytes = Summarize(group.Where(x => x.frameGcCounterBytes >= 0).Select(x => (double)x.frameGcCounterBytes)),
                    mainHotMarkers = allHot.Values.Where(x => x.phase == group.Key).OrderByDescending(x => x.selfMs).Take(20).ToList(),
                    playerHotMarkers = playerHot.Values.Where(x => x.phase == group.Key).OrderByDescending(x => x.selfMs).Take(20).ToList(),
                    allocationSites = allocations.Values.Where(x => x.phase == group.Key).OrderByDescending(x => x.bytes).Take(20).ToList() });
            using (var csv = new StreamWriter(Path.Combine(directory, evidence.frameFile)))
            {
                csv.WriteLine("frame,phase,transition,main_thread_ms,player_loop_ms,player_loop_non_pacing_ms,target_fps_wait_ms,editor_outside_player_ms,synchronization_wait_ms,sampled_main_gc_bytes,sampled_player_gc_bytes,frame_gc_counter_bytes");
                foreach (FrameResult row in frames)
                    csv.WriteLine(string.Join(",", row.frame, row.phase, row.phaseTransition ? 1 : 0,
                        F(row.mainThreadMs), row.hasPlayerLoop ? F(row.playerLoopMs) : "", row.hasPlayerLoop ? F(row.playerLoopNonPacingMs) : "",
                        F(row.targetFpsWaitMs), F(row.editorOutsidePlayerLoopMs), F(row.synchronizationWaitMs),
                        evidence.gcMetadataCalibrated ? row.sampledMainThreadGcBytes.ToString(CultureInfo.InvariantCulture) : "",
                        evidence.gcMetadataCalibrated ? row.sampledPlayerGcBytes.ToString(CultureInfo.InvariantCulture) : "",
                        row.frameGcCounterBytes >= 0 ? row.frameGcCounterBytes.ToString(CultureInfo.InvariantCulture) : ""));
            }
        }

        static FrameResult AnalyzeFrame(RawFrameDataView raw, Dictionary<int, string> names,
            Dictionary<string, HotMarker> allHot, Dictionary<string, HotMarker> playerHot,
            Dictionary<string, AllocationSite> allocations, ref string phase)
        {
            int count = raw.sampleCount;
            var nodes = new Node[count]; var stack = new int[count]; var allocationBytes = new long[count]; int depth = 0;
            var players = new List<Interval>(); var editors = new List<Interval>();
            var pacing = new List<Interval>(); var sync = new List<Interval>();
            var row = new FrameResult { frame = raw.frameIndex, sampleCount = count, mainThreadMs = raw.frameTimeMs, phase = phase };
            int gcMarker = raw.GetMarkerId("GC.Alloc");
            int counter = raw.GetMarkerId("GC Allocated In Frame");
            if (counter != FrameDataView.invalidMarkerId && raw.HasCounterValue(counter)) row.frameGcCounterBytes = raw.GetCounterValueAsLong(counter);
            for (int i = 0; i < count; i++)
            {
                while (depth > 0 && i >= nodes[stack[depth - 1]].subtreeEnd) depth--;
                int parent = depth == 0 ? -1 : stack[depth - 1];
                int marker = raw.GetSampleMarkerId(i);
                if (!names.TryGetValue(marker, out string name)) names.Add(marker, name = raw.GetSampleName(i) ?? "<unnamed>");
                double start = raw.GetSampleStartTimeMs(i) - raw.frameStartTimeMs;
                double end = start + raw.GetSampleTimeMs(i);
                start = Math.Max(0, start); end = Math.Min(raw.frameTimeMs, Math.Max(start, end));
                double duration = Math.Max(0, end - start);
                var node = new Node { parent = parent, name = name, phase = phase, start = start, end = end, inclusive = duration, self = duration,
                    subtreeEnd = Math.Min(count, i + 1 + raw.GetSampleChildrenCountRecursive(i)),
                    inPlayer = name == "PlayerLoop" || (parent >= 0 && nodes[parent].inPlayer),
                    inPacing = name == "WaitForTargetFPS" || (parent >= 0 && nodes[parent].inPacing),
                    inCalibration = name == CalibrationMarker || (parent >= 0 && nodes[parent].inCalibration) };
                nodes[i] = node;
                if (parent >= 0) nodes[parent].self -= Math.Max(0, Math.Min(nodes[parent].end, end) - Math.Max(nodes[parent].start, start));
                if (node.subtreeEnd > i + 1) stack[depth++] = i;
                if (name == "PlayerLoop") players.Add(new Interval(start, end));
                if (name == "EditorLoop") editors.Add(new Interval(start, end));
                if (name == "WaitForTargetFPS") pacing.Add(new Interval(start, end));
                if (IsSynchronization(name)) sync.Add(new Interval(start, end));
                if (name.StartsWith(PhasePrefix, StringComparison.Ordinal))
                { phase = name.Substring(PhasePrefix.Length); row.phase = phase; row.phaseTransition = true; }
                if (marker == gcMarker && raw.GetSampleMetadataCount(i) > 0)
                {
                    long bytes = raw.GetSampleMetadataAsLong(i, 0);
                    if (bytes < 0) continue;
                    row.sampledMainThreadGcBytes += bytes; if (node.inPlayer) row.sampledPlayerGcBytes += bytes;
                    if (node.inCalibration) evidence.allocationCalibrationBytes += bytes;
                    allocationBytes[i] = bytes;
                }
            }
            players = Merge(players); editors = Merge(editors); pacing = Merge(pacing); sync = Merge(sync);
            row.hasPlayerLoop = players.Count > 0;
            row.playerLoopMs = Length(players); row.targetFpsWaitMs = Length(pacing);
            row.playerLoopNonPacingMs = Math.Max(0, row.playerLoopMs - Intersection(players, pacing));
            row.editorOutsidePlayerLoopMs = Math.Max(0, Length(editors) - Intersection(editors, players));
            row.synchronizationWaitMs = Length(sync);
            string aggregatePhase = row.phaseTransition ? "transition:" + row.phase : row.phase;
            for (int i = 0; i < count; i++)
            {
                Node node = nodes[i];
                if (allocationBytes[i] > 0)
                {
                    string scope = node.inPlayer ? "PlayerLoop" : "Editor-or-unscoped";
                    string path = ParentPath(nodes, node.parent), key = aggregatePhase + ":" + scope + ":" + path;
                    if (!allocations.TryGetValue(key, out AllocationSite site))
                        allocations.Add(key, site = new AllocationSite { path = path, scope = scope, phase = aggregatePhase });
                    site.bytes += allocationBytes[i]; site.samples++;
                }
                if (node.inPacing || node.inCalibration || node.name.StartsWith(PhasePrefix, StringComparison.Ordinal)) continue;
                node.self = Math.Max(0, node.self); nodes[i] = node;
                Accumulate(allHot, node, raw.frameIndex, aggregatePhase);
                if (node.inPlayer) Accumulate(playerHot, node, raw.frameIndex, aggregatePhase);
            }
            RecordVehicleBuilds(raw.frameIndex, nodes);
            if (row.playerLoopNonPacingMs > 20 || row.mainThreadMs - row.targetFpsWaitMs > 20)
                row.hottestSamples = Enumerable.Range(0, count).Where(i => !nodes[i].inPacing && !nodes[i].inCalibration)
                    .OrderByDescending(i => nodes[i].self).Take(12).Select(i => new SampleResult { path = ParentPath(nodes, i),
                        scope = nodes[i].inPlayer ? "PlayerLoop" : "Editor-or-unscoped", selfMs = Math.Max(0, nodes[i].self), inclusiveMs = nodes[i].inclusive }).ToList();
            return row;
        }

        // Analysis runs only after native capture has stopped. These summaries never
        // add callbacks, allocations or extra markers to measured gameplay/factory work.
        static void RecordVehicleBuilds(int frame, Node[] nodes)
        {
            for (int at = 0; at < nodes.Length; at++)
            {
                Node build = nodes[at];
                if (build.name != VehicleBuildMarker) continue;
                evidence.vehicleBuildSamplesSeen++;
                if (evidence.vehicleBuilds.Count >= MaximumBuildSummaries)
                { evidence.vehicleBuildSummariesOmitted++; continue; }
                var result = new VehicleBuildResult { frame = frame, sampleIndex = at,
                    phase = build.phase, path = ParentPath(nodes, at),
                    scope = build.inPlayer ? "PlayerLoop" : "Editor-or-unscoped",
                    startMs = build.start, endMs = build.end, inclusiveMs = build.inclusive,
                    descendantSamples = Math.Max(0, build.subtreeEnd - at - 1) };
                var directIntervals = new List<Interval>(); var jitIntervals = new List<Interval>();
                var directChildren = new List<int>(); var descendants = new List<int>();
                for (int child = at + 1; child < build.subtreeEnd; child++)
                {
                    Node node = nodes[child];
                    double start = Math.Max(build.start, node.start), end = Math.Min(build.end, node.end);
                    descendants.Add(child);
                    if (node.parent == at)
                    {
                        result.directChildSamples++; directChildren.Add(child);
                        if (end > start) directIntervals.Add(new Interval(start, end));
                    }
                    // Unity 6000.3 documents this exact marker as Mono method JIT.
                    // Do not infer JIT from opaque native/self time or subtract it twice.
                    if (node.name == "Mono.JIT")
                    {
                        result.monoJitSamples++;
                        if (!result.observedJitMarkerNames.Contains(node.name)) result.observedJitMarkerNames.Add(node.name);
                        if (end > start) jitIntervals.Add(new Interval(start, end));
                    }
                }
                result.directChildUnionMs = Length(Merge(directIntervals));
                result.exclusiveBuildMs = Math.Max(0, build.inclusive - result.directChildUnionMs);
                result.monoJitUnionMs = Length(Merge(jitIntervals));
                result.withoutObservedMonoJitMs = Math.Max(0, build.inclusive - result.monoJitUnionMs);
                result.topSelfChildren = descendants.OrderByDescending(i => nodes[i].self).Take(24)
                    .Select(i => BuildChild(nodes, i)).ToList();
                result.topDirectChildren = directChildren.OrderByDescending(i => nodes[i].inclusive).Take(12)
                    .Select(i => BuildChild(nodes, i)).ToList();
                evidence.vehicleBuilds.Add(result);
            }
        }
        static SampleResult BuildChild(Node[] nodes, int at) => new SampleResult { path = ParentPath(nodes, at),
            scope = nodes[at].inPlayer ? "PlayerLoop" : "Editor-or-unscoped",
            selfMs = Math.Max(0, nodes[at].self), inclusiveMs = nodes[at].inclusive };

        static bool IsSynchronization(string name) => name.StartsWith("Gfx.Wait", StringComparison.Ordinal) ||
            name == "Semaphore.WaitForSignal" || name == "WaitForJobGroupID" || name == "JobHandle.Complete";
        static void Accumulate(Dictionary<string, HotMarker> hot, Node node, int frame, string phase)
        {
            string key = phase + ":" + node.name;
            if (!hot.TryGetValue(key, out HotMarker item)) hot.Add(key, item = new HotMarker { marker = node.name, phase = phase });
            item.samples++; item.selfMs += node.self; item.inclusiveMs += node.inclusive;
            item.maximumSampleMs = Math.Max(item.maximumSampleMs, node.inclusive);
            if (item.lastFrame != frame) { item.frames++; item.lastFrame = frame; }
        }
        static string ParentPath(Node[] nodes, int at)
        {
            var names = new List<string>();
            for (int depth = 0; at >= 0 && depth < 64; depth++, at = nodes[at].parent) names.Add(nodes[at].name);
            names.Reverse(); return string.Join("/", names);
        }
        static List<Interval> Merge(List<Interval> input)
        {
            var result = new List<Interval>();
            foreach (Interval item in input.OrderBy(x => x.start))
            {
                if (item.end <= item.start) continue;
                int last = result.Count - 1;
                if (last < 0 || item.start > result[last].end) result.Add(item);
                else result[last] = new Interval(result[last].start, Math.Max(result[last].end, item.end));
            }
            return result;
        }
        static double Length(List<Interval> intervals) => intervals.Sum(x => x.end - x.start);
        static double Intersection(List<Interval> a, List<Interval> b)
        {
            double total = 0; int i = 0, j = 0;
            while (i < a.Count && j < b.Count)
            { total += Math.Max(0, Math.Min(a[i].end, b[j].end) - Math.Max(a[i].start, b[j].start)); if (a[i].end < b[j].end) i++; else j++; }
            return total;
        }
        static Statistics Summarize(IEnumerable<double> input)
        {
            double[] values = input.OrderBy(x => x).ToArray(); if (values.Length == 0) return new Statistics();
            return new Statistics { count = values.Length, mean = values.Average(), maximum = values[values.Length - 1],
                p50 = values[Math.Max(0, (int)Math.Ceiling(values.Length * .5) - 1)],
                p95 = values[Math.Max(0, (int)Math.Ceiling(values.Length * .95) - 1)],
                p99 = values[Math.Max(0, (int)Math.Ceiling(values.Length * .99) - 1)] };
        }
        static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static void Need(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        static void Save() => File.WriteAllText(Path.Combine(directory, "cpu-attribution.json"), JsonUtility.ToJson(evidence, true));
    }
}
#endif
