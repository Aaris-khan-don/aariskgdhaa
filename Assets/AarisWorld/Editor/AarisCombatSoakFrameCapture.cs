#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Aaris.MapReview.Editor
{
    // Editor QA only. Samples the last complete ProfilerRecorder values at the
    // next EarlyUpdate, paired with the preceding PostLateUpdate footprint.
    // This never runs in a player, changes the frame gate, or subtracts its own
    // allocations from the recorded Editor frame totals.
    internal sealed class AarisCombatSoakFrameCapture : IDisposable
    {
        internal enum Phase { Prewarm, Baseline, Spawn, LoadedWarmup, Loaded, Fixture, Rig, Drain }
        internal const int DamageTextActive = 2048;
        internal const int CombatEvents = 2 | 128 | 256 | 512 | 1024;

        internal struct Sample
        {
            internal int frame, events, precedingEvents, workMask, damageLabels;
            internal int glooTintPasses;
            internal float glooTintMs;
            internal Phase phase;
            internal float cpuMs, intervalMs, controllerWallMs, playerFireWallMs, tryFireWallMs;
            internal long totalGc, observerGc, controllerGc, observerAllocations, controllerAllocations;
            internal bool directorEnabled;
        }

        internal sealed class Buffer
        {
            private readonly Sample[] rows;
            private readonly int[] phaseCounts = new int[8];
            internal int Count { get; private set; }
            internal bool Overflowed { get; private set; }
            internal int Capacity => rows.Length;
            internal Sample this[int index] => rows[index];
            internal Buffer(int capacity)
            {
                if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
                rows = new Sample[capacity];
            }
            internal bool Append(Sample sample)
            {
                if (Count == rows.Length) { Overflowed = true; return false; }
                rows[Count++] = sample;
                phaseCounts[(int)sample.phase]++;
                return true;
            }
            internal int CountIn(Phase phase) => phaseCounts[(int)phase];
        }

        // Exact frame keys prevent a gap/pause from turning an old event into
        // a freshly observed shot. The following three frames remain tagged
        // even when native/UI work is deferred out of the event callback.
        internal sealed class EventHistory
        {
            private readonly int[] frames = new int[8], masks = new int[8];
            internal void Record(int frame, int mask)
            { int index = frame & 7; frames[index] = frame; masks[index] = mask; }
            internal int Preceding(int frame)
            {
                int mask = 0;
                for (int delta = 1; delta <= 3; delta++)
                {
                    int wanted = frame - delta, index = wanted & 7;
                    if (frames[index] == wanted) mask |= masks[index];
                }
                return mask;
            }
        }

        private struct BeginObservation { }
        private struct EndObservation { }
        private static AarisCombatSoakFrameCapture active;
        private readonly Func<int> activityFrame, activity, workMask, damageLabels;
        private readonly Func<bool> directorEnabled;
        private readonly EventHistory eventHistory = new EventHistory();
        private readonly long[] controllerTicks = new long[16];
        private readonly long[] playerFireTicks = new long[16], tryFireTicks = new long[16];
        private readonly int[] controllerFrames = new int[16];
        private readonly long[] controllerBytes = new long[16], controllerEvents = new long[16];
        private AarisCombatSoakAllocationScope allocationScope;
        private ProfilerRecorder cpu, gc;
        private Sample end;
        private int endFrame = -1, capturedFrame = -1, earlyFrame = -1;
        private int acceptedShotFrame = -1, acceptedShotVersion, acceptedTintPasses;
        private float acceptedTintMs;
        private long earlyGc, earlyAllocations;
        private Exception observerError;
        internal readonly Buffer Samples;
        private Phase phase;
        internal Phase CurrentPhase
        {
            get => phase;
            set
            {
                phase = value;
                // EditorApplication.update may run after PostLateUpdate.
                // If a functional fixture starts then, label that transition
                // frame honestly before its next completed-counter sample.
                if (endFrame == Time.frameCount && capturedFrame != endFrame)
                    end.phase = value;
            }
        }
        internal int CounterUnavailableFrames { get; private set; }
        internal int FrameGaps { get; private set; }
        internal int MeasuredFrameGaps { get; private set; }
        internal long PeakObserverGc { get; private set; }
        internal long TotalObserverGc { get; private set; }
        internal long PeakControllerGc { get; private set; }
        internal long PeakObserverAllocations { get; private set; }
        internal long TotalObserverAllocations { get; private set; }
        internal long PeakControllerAllocations { get; private set; }
        internal bool ScopeByteCounterSupported => allocationScope.ByteCounterSupported;
        internal int ObserverSamples { get; private set; }

        internal AarisCombatSoakFrameCapture(Func<int> frameReader, Func<int> activityReader,
            Func<int> workReader, Func<int> labelReader, Func<bool> directorReader,
            int capacity = 131072)
        {
            if (active != null) throw new InvalidOperationException("CAPTURE_ALREADY_ACTIVE");
            activityFrame = frameReader; activity = activityReader;
            workMask = workReader; damageLabels = labelReader; directorEnabled = directorReader;
            Samples = new Buffer(capacity);
            try
            {
                allocationScope = new AarisCombatSoakAllocationScope();
                cpu = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
                gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
                PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
                Remove(ref loop);
                Install(ref loop);
                PlayerLoop.SetPlayerLoop(loop);
                // No observation can run until SetPlayerLoop returns. Publish
                // ownership only after successful installation so a failed
                // constructor cannot leave an active owner or native counters.
                active = this;
            }
            catch
            {
                if (cpu.Valid) cpu.Dispose();
                if (gc.Valid) gc.Dispose();
                if (allocationScope != null) allocationScope.Dispose();
                throw;
            }
        }

        private static void Install(ref PlayerLoopSystem group)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            if (old == null) return;
            if (group.type == typeof(EarlyUpdate) || group.type == typeof(PostLateUpdate))
            {
                bool first = group.type == typeof(EarlyUpdate);
                var next = new PlayerLoopSystem[old.Length + 1];
                Array.Copy(old, 0, next, first ? 1 : 0, old.Length);
                next[first ? 0 : old.Length] = new PlayerLoopSystem {
                    type = first ? typeof(BeginObservation) : typeof(EndObservation),
                    updateDelegate = first ? Begin : End
                };
                group.subSystemList = next;
                return;
            }
            for (int i = 0; i < old.Length; i++) Install(ref old[i]);
        }

        private static void Remove(ref PlayerLoopSystem group)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            if (old == null) return;
            int keep = 0;
            for (int i = 0; i < old.Length; i++)
                if (old[i].type != typeof(BeginObservation) && old[i].type != typeof(EndObservation)) keep++;
            if (keep != old.Length)
            {
                var next = new PlayerLoopSystem[keep];
                for (int i = 0, n = 0; i < old.Length; i++)
                    if (old[i].type != typeof(BeginObservation) && old[i].type != typeof(EndObservation)) next[n++] = old[i];
                group.subSystemList = old = next;
            }
            for (int i = 0; i < old.Length; i++) Remove(ref old[i]);
        }

        private static void Begin()
        {
            AarisCombatSoakFrameCapture capture = active;
            if (capture == null || capture.observerError != null) return;
            int frame = Time.frameCount;
            try
            {
                capture.allocationScope.Start();
                capture.earlyFrame = frame;
                if (capture.endFrame >= 0 && capture.capturedFrame != capture.endFrame)
                {
                    if (capture.endFrame == frame - 1)
                    {
                        Sample row = capture.end;
                        // Editor control can submit an accepted shot after the
                        // player's PostLateUpdate. Include those same-frame marks
                        // before any new-frame gameplay/BeginBudgetFrame runs.
                        if (capture.activityFrame() == row.frame)
                        {
                            // Editor player shots are recorded only after the
                            // real gun accepted them. Preserve their same-frame
                            // footprint when refreshing late native gate marks.
                            row.events = capture.activity() | (row.events & 2);
                            row.workMask = capture.workMask();
                        }
                        row.damageLabels = capture.damageLabels();
                        row.events &= ~DamageTextActive;
                        if (row.damageLabels > 0) row.events |= DamageTextActive;
                        capture.eventHistory.Record(row.frame,
                            row.events & (CombatEvents | DamageTextActive));
                        row.precedingEvents = capture.eventHistory.Preceding(row.frame);
                        bool available = capture.cpu.Valid && capture.cpu.Count > 0 &&
                            capture.cpu.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds &&
                            capture.gc.Valid && capture.gc.Count > 0 &&
                            capture.gc.UnitType == ProfilerMarkerDataUnit.Bytes;
                        row.cpuMs = available ? capture.cpu.LastValue * .000001f : -1f;
                        row.totalGc = available ? capture.gc.LastValue : -1;
                        row.intervalMs = Time.unscaledDeltaTime * 1000f;
                        int index = row.frame & 15;
                        row.controllerGc = capture.ScopeByteCounterSupported
                            ? (capture.controllerFrames[index] == row.frame ? capture.controllerBytes[index] : 0) : -1;
                        row.controllerAllocations = capture.controllerFrames[index] == row.frame
                            ? capture.controllerEvents[index] : 0;
                        // Pair only the callback for this exact completed frame. Never
                        // subtract it from the raw interval or profiler counters.
                        bool paired = capture.controllerFrames[index] == row.frame;
                        row.controllerWallMs = paired ? WallMs(capture.controllerTicks[index]) : -1f;
                        row.playerFireWallMs = paired ? WallMs(capture.playerFireTicks[index]) : -1f;
                        row.tryFireWallMs = paired ? WallMs(capture.tryFireTicks[index]) : -1f;
                        capture.PeakControllerGc = Math.Max(capture.PeakControllerGc, row.controllerGc);
                        capture.PeakControllerAllocations = Math.Max(capture.PeakControllerAllocations, row.controllerAllocations);
                        if (!available) capture.CounterUnavailableFrames++;
                        capture.Samples.Append(row);
                        // The setup/first native bindings are intentionally outside
                        // this warm observer gate; measured baseline/loaded phases
                        // begin after their existing forty/eighty-frame warmups.
                        if (row.phase == Phase.Baseline || row.phase == Phase.Loaded)
                        {
                            capture.ObserverSamples++;
                            capture.PeakObserverGc = Math.Max(capture.PeakObserverGc, row.observerGc);
                            if (row.observerGc >= 0) capture.TotalObserverGc += row.observerGc;
                            capture.PeakObserverAllocations = Math.Max(capture.PeakObserverAllocations, row.observerAllocations);
                            capture.TotalObserverAllocations += row.observerAllocations;
                        }
                    }
                    else
                    {
                        capture.FrameGaps++;
                        if (capture.end.phase == Phase.Baseline || capture.end.phase == Phase.Loaded)
                            capture.MeasuredFrameGaps++;
                    }
                    capture.capturedFrame = capture.endFrame;
                }
            }
            catch (Exception error)
            {
                capture.observerError = error;
                capture.allocationScope.Abort();
            }
            finally { capture.CompleteObservation(true, frame); }
        }

        private static void End()
        {
            AarisCombatSoakFrameCapture capture = active;
            if (capture == null || capture.observerError != null) return;
            int frame = Time.frameCount;
            try
            {
                capture.allocationScope.Start();
                int mask = capture.activityFrame() == frame ? capture.activity() : 0;
                if (capture.acceptedShotFrame == frame) mask |= 2;
                int work = capture.activityFrame() == frame ? capture.workMask() : 0;
                int labels = capture.damageLabels();
                capture.eventHistory.Record(frame, (mask & CombatEvents) | (labels > 0 ? DamageTextActive : 0));
                capture.end = new Sample {
                    frame = frame, phase = capture.CurrentPhase, events = mask,
                    precedingEvents = capture.eventHistory.Preceding(frame),
                    workMask = work, damageLabels = labels,
                    directorEnabled = capture.directorEnabled()
                };
                capture.end.glooTintMs = -1f;
                if (capture.acceptedShotFrame == frame) capture.CopyShotTint();
                if (labels > 0) capture.end.events |= DamageTextActive;
                capture.endFrame = frame;
            }
            catch (Exception error)
            {
                capture.observerError = error;
                capture.allocationScope.Abort();
            }
            finally { capture.CompleteObservation(false, frame); }
        }

        private void CompleteObservation(bool early, int frame)
        {
            if (!allocationScope.IsRunning) return;
            try
            {
                AarisCombatSoakAllocationScope.Measurement observed = allocationScope.Stop();
                if (early)
                {
                    earlyGc = ScopeByteCounterSupported ? observed.bytes : -1;
                    earlyAllocations = observed.events;
                }
                else
                {
                    end.observerGc = ScopeByteCounterSupported
                        ? (earlyFrame == frame ? earlyGc : 0) + observed.bytes : -1;
                    end.observerAllocations = (earlyFrame == frame ? earlyAllocations : 0) + observed.events;
                }
            }
            catch (Exception error)
            {
                // Preserve the first observer failure, stop both callbacks,
                // and reject the run explicitly during its integrity check.
                if (observerError == null) observerError = error;
                allocationScope.Abort();
            }
        }

        private static float WallMs(long ticks) => ticks < 0 ? -1f :
            (float)(ticks * (1000d / System.Diagnostics.Stopwatch.Frequency));

        internal void RecordController(int frame, long bytes, long events, long elapsedTicks,
            long playerTicks = -1, long gunTicks = -1)
        {
            int index = frame & 15;
            if (controllerFrames[index] != frame)
            {
                controllerFrames[index] = frame;
                controllerBytes[index] = controllerEvents[index] = controllerTicks[index] = 0;
                playerFireTicks[index] = tryFireTicks[index] = -1;
            }
            controllerTicks[index] += elapsedTicks;
            // Zero ticks is a measured call. Keep absent scopes distinct, even
            // when another callback in the same frame has no firing work.
            if (playerTicks >= 0) playerFireTicks[index] = Math.Max(0L, playerFireTicks[index]) + playerTicks;
            if (gunTicks >= 0) tryFireTicks[index] = Math.Max(0L, tryFireTicks[index]) + gunTicks;
            if (bytes < 0) controllerBytes[index] = -1;
            else if (controllerBytes[index] >= 0) controllerBytes[index] += bytes;
            controllerEvents[index] += events;
        }

        private void CopyShotTint()
        {
            end.glooTintPasses = acceptedTintPasses;
            end.glooTintMs = acceptedTintMs;
        }

        internal void RecordAcceptedPlayerShot(int frame, int version, long tintPasses, long tintTicks)
        {
            if (frame != Time.frameCount || frame == acceptedShotFrame || version != acceptedShotVersion + 1)
                throw new InvalidOperationException("ACCEPTED_PLAYER_SHOT_FRAME_OR_VERSION_INVALID");
            if (tintPasses < 0 || tintPasses > int.MaxValue || tintTicks < 0 || (tintPasses == 0 && tintTicks != 0))
                throw new InvalidOperationException("ACCEPTED_PLAYER_SHOT_TINT_INVALID");
            acceptedTintPasses = (int)tintPasses;
            acceptedTintMs = tintPasses > 0 ? WallMs(tintTicks) : -1f;
            acceptedShotFrame = frame;
            acceptedShotVersion = version;
            // EditorApplication.update can submit a real shot after the
            // current PostLateUpdate. Amend only that not-yet-exported row;
            // the following EarlyUpdate still samples unchanged raw counters.
            if (endFrame == frame && capturedFrame != frame)
            {
                end.events |= 2;
                CopyShotTint();
                eventHistory.Record(frame, end.events & (CombatEvents | DamageTextActive));
            }
        }

        internal void AssertObserverHealthy()
        {
            if (observerError != null)
                throw new InvalidOperationException("FRAME_OBSERVER_FAILED " +
                    observerError.GetType().Name + ": " + observerError.Message, observerError);
        }

        internal void AssertMeasurementIntegrity()
        {
            AssertObserverHealthy();
            if (Samples.Overflowed) throw new InvalidOperationException("FRAME_CAPTURE_OVERFLOW");
            if (MeasuredFrameGaps != 0) throw new InvalidOperationException("MEASURED_FRAME_CAPTURE_GAPS");
            if (ObserverSamples == 0) throw new InvalidOperationException("FRAME_CAPTURE_NO_MEASURED_SAMPLES");
            if (PeakObserverAllocations != 0 || (ScopeByteCounterSupported && PeakObserverGc != 0))
                throw new InvalidOperationException("FRAME_OBSERVER_ALLOCATED");
            for (int i = 0; i < Samples.Count; i++)
            {
                Sample row = Samples[i];
                if (row.phase != Phase.Baseline && row.phase != Phase.Loaded) continue;
                if (row.totalGc < 0 || row.cpuMs <= 0f)
                    throw new InvalidOperationException("FRAME_COUNTERS_UNAVAILABLE");
                if (row.phase == Phase.Loaded && !row.directorEnabled)
                    throw new InvalidOperationException("PRODUCTION_DIRECTOR_DISABLED_DURING_CAPTURE");
            }
        }

        private static string FormatTime(float ms) =>
            ms >= 0f ? ms.ToString("F4", CultureInfo.InvariantCulture) : "UNAVAILABLE";

        internal void WriteCsv(string path)
        {
            // Export after observation stops: no per-spike IO/string formatting
            // can perturb the recorded workload. Every observed frame is kept,
            // including >20ms frames and the three-frame combat aftermath.
            using (var output = new StreamWriter(path, false))
            {
                output.WriteLine("frame,phase,main_thread_ms,frame_interval_ms,total_gc_bytes,observer_gc_bytes,controller_gc_bytes,observer_gc_alloc_events,controller_gc_alloc_events,events,preceding_3_frame_events,work_mask,active_damage_labels,production_director_enabled,over_20ms,controller_wall_ms,player_fire_wall_ms,try_fire_wall_ms,gloo_tint_passes,gloo_tint_wall_ms");
                for (int i = 0; i < Samples.Count; i++)
                {
                    Sample row = Samples[i];
                    output.Write(row.frame); output.Write(','); output.Write(row.phase); output.Write(',');
                    output.Write(row.cpuMs.ToString("F4", CultureInfo.InvariantCulture)); output.Write(',');
                    output.Write(row.intervalMs.ToString("F4", CultureInfo.InvariantCulture)); output.Write(',');
                    output.Write(row.totalGc); output.Write(',');
                    if (row.observerGc >= 0) output.Write(row.observerGc); else output.Write("UNAVAILABLE");
                    output.Write(',');
                    if (row.controllerGc >= 0) output.Write(row.controllerGc); else output.Write("UNAVAILABLE");
                    output.Write(','); output.Write(row.observerAllocations); output.Write(',');
                    output.Write(row.controllerAllocations); output.Write(','); output.Write(row.events); output.Write(',');
                    output.Write(row.precedingEvents); output.Write(','); output.Write(row.workMask); output.Write(',');
                    output.Write(row.damageLabels); output.Write(','); output.Write(row.directorEnabled ? 1 : 0); output.Write(',');
                    output.Write(row.cpuMs > 20f || row.intervalMs > 20f ? 1 : 0); output.Write(',');
                    output.Write(FormatTime(row.controllerWallMs)); output.Write(',');
                    output.Write(FormatTime(row.playerFireWallMs)); output.Write(',');
                    output.Write(FormatTime(row.tryFireWallMs)); output.Write(',');
                    output.Write(row.glooTintPasses); output.Write(',');
                    output.WriteLine(FormatTime(row.glooTintMs));
                }
            }
        }

        public void Dispose()
        {
            try
            {
                if (ReferenceEquals(active, this))
                {
                    active = null;
                    PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
                    Remove(ref loop);
                    PlayerLoop.SetPlayerLoop(loop);
                }
            }
            finally
            {
                if (cpu.Valid) cpu.Dispose();
                if (gc.Valid) gc.Dispose();
                if (allocationScope != null) allocationScope.Dispose();
            }
        }
    }

    // Unity's Mono may return zero for GC.GetAllocatedBytesForCurrentThread
    // even when arrays were allocated. Require a positive native GC.Alloc
    // control before accepting any zero; bytes remain explicitly optional.
    // The documented stopped synchronous recorder scope measures allocation
    // EVENT COUNT, never interpreting the marker's time Value as byte size.
    internal sealed class AarisCombatSoakAllocationScope : IDisposable
    {
        internal struct Measurement { internal long events, bytes; }
        private const int ControlBytes = 65536;
        private ProfilerRecorder recorder;
        private byte[] retainedControl;
        private long byteStart;
        internal bool IsRunning { get; private set; }
        internal bool ByteCounterSupported { get; private set; }

        internal AarisCombatSoakAllocationScope()
        {
            try
            {
                recorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "GC.Alloc", 1,
                    ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
                if (!recorder.Valid) throw new InvalidOperationException("GC_ALLOC_SCOPE_UNAVAILABLE");
                recorder.Stop();
                // Warm recorder/native bindings and both sample/count paths.
                KnownAllocation();
                Measurement positive = KnownAllocation();
                Start(); Measurement quiet = Stop();
                if (positive.events != 1 || quiet.events != 0)
                    throw new InvalidOperationException("GC_ALLOC_SCOPE_CONTROL_FAILED");
                ByteCounterSupported = positive.bytes >= ControlBytes && quiet.bytes == 0;
                retainedControl = null;
            }
            catch { if (recorder.Valid) recorder.Dispose(); throw; }
        }

        private Measurement KnownAllocation()
        {
            Start();
            retainedControl = new byte[ControlBytes];
            retainedControl[retainedControl.Length - 1] = 1;
            return Stop();
        }

        internal void Start()
        {
            if (IsRunning) throw new InvalidOperationException("GC_ALLOC_SCOPE_REENTRY");
            try
            {
                recorder.Reset(); recorder.Start();
                byteStart = GC.GetAllocatedBytesForCurrentThread();
                IsRunning = true;
            }
            catch { Abort(); throw; }
        }

        internal Measurement Stop()
        {
            if (!IsRunning) throw new InvalidOperationException("GC_ALLOC_SCOPE_NOT_RUNNING");
            try
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread() - byteStart;
                recorder.Stop(); IsRunning = false;
                if (recorder.WrappedAround || recorder.Count > 1)
                    throw new InvalidOperationException("GC_ALLOC_SCOPE_OVERFLOW");
                return new Measurement {
                    events = recorder.Count == 0 ? 0 : recorder.GetSample(0).Count, bytes = bytes
                };
            }
            catch { Abort(); throw; }
        }

        internal static void VerifyNestedControls(AarisCombatSoakAllocationScope outer,
            AarisCombatSoakAllocationScope inner)
        {
            try
            {
                outer.Start();
                Measurement innerPositive = inner.KnownAllocation();
                outer.retainedControl = new byte[ControlBytes];
                outer.retainedControl[0] = 1;
                Measurement outerPositive = outer.Stop();
                if (innerPositive.events != 1 || outerPositive.events != 2)
                    throw new InvalidOperationException("NESTED_GC_ALLOC_POSITIVE_CONTROL_FAILED");
                outer.Start(); inner.Start();
                Measurement innerQuiet = inner.Stop();
                Measurement outerQuiet = outer.Stop();
                if (innerQuiet.events != 0 || outerQuiet.events != 0)
                    throw new InvalidOperationException("NESTED_GC_ALLOC_QUIET_CONTROL_FAILED");
            }
            catch { inner.Abort(); outer.Abort(); throw; }
            finally { inner.retainedControl = null; outer.retainedControl = null; }
        }

        // Only used after an already-failed observation. Cleanup cannot
        // replace its original exception or let a recorder survive in flight.
        internal void Abort()
        {
            try { if (recorder.Valid) recorder.Stop(); }
            catch { }
            finally
            {
                try { if (recorder.Valid) recorder.Dispose(); }
                catch { }
                IsRunning = false;
            }
        }

        public void Dispose()
        {
            try { if (recorder.Valid) recorder.Dispose(); }
            finally { IsRunning = false; }
        }
    }
}
#endif
