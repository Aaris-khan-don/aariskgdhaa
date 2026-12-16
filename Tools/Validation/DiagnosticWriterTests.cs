using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Aaris.MapReview;

static class DiagnosticWriterRegressions
{
    static int assertions;
    static string testRoot;
    static readonly int MainThread = Thread.CurrentThread.ManagedThreadId;
    static void Check(bool condition, string message)
    {
        Interlocked.Increment(ref assertions);
        if (!condition) throw new Exception(message);
    }
    static void Wait(ManualResetEventSlim signal, string message)
    {
        Check(signal.Wait(5000), message);
    }
    static void Drain(AarisDiagnosticWriter writer, long session)
    {
        Check(SpinWait.SpinUntil(() => {
            var state = writer.ReadSnapshot(session);
            return !state.workerRunning && state.pendingOperations == 0;
        }, 5000), "writer did not drain");
    }
    static bool Marker(string text) => text.StartsWith("{\"reason\":\"diagnostics-backlog\"");
    static string Report(int id, int size = 512) => id.ToString("D8") + "|" + new string('x', size);

    sealed class Sink
    {
        internal readonly List<string> Reports = new List<string>();
        internal readonly List<string> Rotations = new List<string>();
        internal readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
        internal readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
        internal bool BlockRotation, BlockAppend, ThrowAppend, FailRotation;
        internal int currentCalls, maximumCalls, totalCalls;
        void Enter()
        {
            Check(Thread.CurrentThread.ManagedThreadId != MainThread, "file I/O on main thread");
            int active = Interlocked.Increment(ref currentCalls);
            if (active > maximumCalls) maximumCalls = active;
            Interlocked.Increment(ref totalCalls);
            Check(active == 1, "overlapping writer callbacks");
        }
        internal string Rotate(string path)
        {
            Enter();
            try
            {
                Rotations.Add(path);
                if (BlockRotation) { Entered.Set(); Wait(Release, "rotation gate"); }
                return FailRotation ? "rotation denied" : null;
            }
            finally { Interlocked.Decrement(ref currentCalls); }
        }
        internal string Append(string path, string report)
        {
            Enter();
            try
            {
                if (BlockAppend && !Marker(report))
                {
                    BlockAppend = false;
                    Entered.Set(); Wait(Release, "append gate");
                    if (ThrowAppend) throw new IOException("storage test fault");
                }
                Reports.Add(report);
                return null;
            }
            finally { Interlocked.Decrement(ref currentCalls); }
        }
    }

    static void BlockedWriterIsBounded()
    {
        var sink = new Sink { BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("blocked");
        try
        {
            Wait(sink.Entered, "background rotation did not start");
            Check(writer.Enqueue(session, "start", Report(0)), "start rejected");
            var old = new List<WeakReference>();
            var elapsed = Stopwatch.StartNew();
            for (int i = 1; i <= 30000; i++)
            {
                string report = Report(i);
                if (i <= 1000) old.Add(new WeakReference(report));
                string reason = i % 7 == 0 ? "sample" : "frame-stall";
                bool accepted = writer.Enqueue(session, reason, report);
                Check(accepted || reason == "sample", "urgent report rejected");
            }
            Check(elapsed.ElapsedMilliseconds < 3000, "blocked I/O blocked caller");
            var blocked = writer.ReadSnapshot(session);
            Check(blocked.workerRunning && blocked.pendingOperations == AarisDiagnosticWriter.Capacity, "bounded pending count");
            Check(blocked.pendingReportCharacters <= AarisDiagnosticWriter.Capacity * AarisDiagnosticWriter.MaximumReportCharacters, "bounded retained characters");
            Check(sink.totalCalls == 1, "blocked rotation started extra workers");
            Check(blocked.discardedReports == 30001 - AarisDiagnosticWriter.Capacity, "exact overflow count");
            Check(blocked.discardedUrgentReports > 0, "urgent loss not counted");
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            int alive = 0;
            foreach (var reference in old) if (reference.IsAlive) alive++;
            Check(alive <= AarisDiagnosticWriter.Capacity, "evicted reports retained by a closure: " + alive);
            Check(!writer.Enqueue(session, "low-memory", new string('z', AarisDiagnosticWriter.MaximumReportCharacters + 1)), "oversized report accepted");
            Check(writer.ReadSnapshot(session).oversizedReports == 1, "oversized loss not recorded");
            writer.Enqueue(session, "pause", Report(30001));
            writer.Enqueue(session, "quit", Report(30002));
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        Check(sink.maximumCalls == 1, "more than one writer");
        int previous = -1, fullReports = 0;
        bool start = false, pause = false, quit = false, marker = false;
        foreach (string report in sink.Reports)
        {
            if (Marker(report)) { marker = true; continue; }
            int id = int.Parse(report.Substring(0, 8));
            Check(id > previous, "retained FIFO order changed");
            previous = id; fullReports++;
            start |= id == 0; pause |= id == 30001; quit |= id == 30002;
        }
        Check(fullReports == AarisDiagnosticWriter.Capacity, "wrong full report count");
        Check(start && pause && quit && marker, "lost start/pause/quit or explicit loss record");
        Check(writer.ReadSnapshot(session).pendingReportCharacters == 0, "queue holds drained strings");
    }

    static void LowerPriorityCannotEvictUrgent()
    {
        var sink = new Sink { BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("priority");
        try
        {
            Wait(sink.Entered, "priority rotation");
            for (int i = 0; i < AarisDiagnosticWriter.Capacity; i++)
                Check(writer.Enqueue(session, i % 2 == 0 ? "pause" : "quit", Report(i)), "terminal report rejected");
            for (int i = 0; i < 10000; i++)
                Check(!writer.Enqueue(session, "sample", Report(i + 100)), "periodic report displaced urgent evidence");
            Check(!writer.Enqueue(session, "frame-stall", "lower priority stall"), "stall displaced terminal evidence");
            Check(!writer.Enqueue(session, "start", "lower priority start"), "start displaced terminal evidence");
            var state = writer.ReadSnapshot(session);
            Check(state.pendingOperations == AarisDiagnosticWriter.Capacity && state.discardedReports == 10002 &&
                state.discardedUrgentReports == 2, "priority rejection accounting");
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        int expected = 0;
        foreach (var report in sink.Reports)
        {
            if (Marker(report)) continue;
            Check(int.Parse(report.Substring(0, 8)) == expected++, "terminal FIFO changed under periodic flood");
        }
        Check(expected == AarisDiagnosticWriter.Capacity, "terminal reports missing");
    }

    static void TerminalReportsSurviveDestroy()
    {
        var sink = new Sink { BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("terminal");
        try
        {
            Wait(sink.Entered, "terminal rotation");
            writer.Enqueue(session, "start", "start");
            writer.Enqueue(session, "frame-stall", "stall");
            writer.Enqueue(session, "pause", "pause");
            writer.Enqueue(session, "quit", "quit");
            writer.EndSession(session);
            Check(!writer.Enqueue(session, "sample", "after destroy"), "closed scene can enqueue");
            var state = writer.ReadSnapshot(session);
            Check(state.pendingOperations == 2 && state.canceledReports == 2, "nonterminal cancellation");
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        Check(sink.Reports.Count == 3 && Marker(sink.Reports[0]) &&
            sink.Reports[1] == "pause" && sink.Reports[2] == "quit", "terminal ordering after destroy");
        Check(sink.Reports[0].Contains("\"canceledReports\":2"), "cancellation evidence absent at quit");
    }

    static void RestartRotationAndCancellation()
    {
        string directory = Path.Combine(testRoot, "files");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "current.jsonl");
        string previous = Path.Combine(directory, "previous.jsonl");
        File.WriteAllText(path, "old process\n");
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        int rotations = 0, appends = 0;
        var writer = new AarisDiagnosticWriter(p => {
            Check(Thread.CurrentThread.ManagedThreadId != MainThread, "rotation ran on caller");
            Interlocked.Increment(ref rotations);
            File.Copy(p, previous, true);
            File.WriteAllText(p, "");
            return null;
        }, (p, report) => {
            Check(Thread.CurrentThread.ManagedThreadId != MainThread, "append ran on caller");
            Interlocked.Increment(ref appends);
            if (report == "old blocked") { entered.Set(); Wait(release, "file append gate"); }
            File.AppendAllText(p, report + "\n");
            return null;
        });
        long first = writer.BeginSession(path);
        Drain(writer, first);
        writer.Enqueue(first, "frame-stall", "old blocked");
        long third = 0;
        try
        {
            Wait(entered, "old append did not start");
            writer.Enqueue(first, "sample", "old periodic");
            writer.Enqueue(first, "pause", "old pause");
            writer.Enqueue(first, "quit", "old quit");
            writer.EndSession(first);
            long second = writer.BeginSession(path);
            writer.Enqueue(second, "sample", "canceled match");
            writer.EndSession(second);
            third = writer.BeginSession(path);
            writer.Enqueue(third, "start", "new start");
            var state = writer.ReadSnapshot(third);
            writer.EndSession(0); // An Awake failure never owned a writer session.
            Check(writer.ReadSnapshot(third).pendingOperations == state.pendingOperations,
                "uninitialized component canceled another scene's diagnostics");
            Check(rotations == 1 && appends == 1, "new session raced blocked old write");
            Check(state.canceledRotations == 1 && state.canceledReports == 2, "queued rotation cancellation");
            writer.EndSession(first); // Delayed old teardown must not cancel current rotation.
            Check(writer.Enqueue(third, "sample", "new sample"), "old teardown closed new session");
        }
        finally { release.Set(); }
        Drain(writer, third);
        string oldLog = File.ReadAllText(previous), newLog = File.ReadAllText(path);
        Check(rotations == 2, "canceled match rotated log");
        Check(oldLog.Contains("old blocked\n") && oldLog.Contains("old pause\n") && oldLog.Contains("old quit\n"), "previous match evidence lost");
        Check(!oldLog.Contains("old periodic") && !oldLog.Contains("canceled match"), "canceled work executed");
        Check(newLog.Contains("new start\n") && newLog.Contains("new sample\n"), "new match missing");
        Check(!newLog.Contains("old blocked") && !newLog.Contains("old pause") && !newLog.Contains("old quit"), "old write corrupted new current file");
    }

    static void RapidRestartDoesNotRetainSessions()
    {
        var sink = new Sink { BlockAppend = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("initial");
        Drain(writer, session);
        writer.Enqueue(session, "start", "blocked");
        try
        {
            Wait(sink.Entered, "restart blocking append");
            for (int i = 0; i < 10000; i++)
            {
                writer.EndSession(session);
                session = writer.BeginSession("unused-path-" + i);
                writer.Enqueue(session, "sample", "unused report");
                writer.EndSession(session);
                Check(writer.ReadSnapshot(session).pendingOperations == 0, "obsolete session retained");
            }
            session = writer.BeginSession("final");
            writer.Enqueue(session, "start", "final report");
            Check(writer.ReadSnapshot(session).pendingOperations == 2, "final boundary missing");
            Check(sink.Rotations.Count == 1, "abandoned sessions ran while blocked");
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        Check(sink.Rotations.Count == 2 && sink.Rotations[1] == "final", "obsolete rotation ran after unblock");
        Check(writer.ReadSnapshot(session).canceledRotations == 10000, "lost canceled rotation count");
    }

    static void ErrorAndRecovery()
    {
        var sink = new Sink { FailRotation = true, BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long failed = writer.BeginSession("failure");
        try
        {
            Wait(sink.Entered, "failing rotation");
            writer.Enqueue(failed, "start", "must not append");
            writer.Enqueue(failed, "quit", "must not append quit");
        }
        finally { sink.Release.Set(); }
        Drain(writer, failed);
        var state = writer.ReadSnapshot(failed);
        Check(state.sessionFailed && state.writeFailures == 1 && state.canceledReports == 2, "failed rotation state");
        Check(sink.Reports.Count == 0, "append followed failed rotation");
        string error;
        Check(writer.TryTakeError(out error) && error == "rotation denied", "rotation error hidden");
        Check(!writer.TryTakeError(out error), "error emitted repeatedly");
        Check(!writer.Enqueue(failed, "sample", "later"), "failed writer accepted more work");
        sink.FailRotation = sink.BlockRotation = false;
        long recovered = writer.BeginSession("recovery");
        writer.Enqueue(recovered, "start", "recovered");
        Drain(writer, recovered);
        Check(!writer.ReadSnapshot(recovered).sessionFailed && sink.Reports.Contains("recovered"), "new session did not recover");

        var older = new Sink { BlockAppend = true, ThrowAppend = true };
        var secondWriter = new AarisDiagnosticWriter(older.Rotate, older.Append);
        long before = secondWriter.BeginSession("before");
        Drain(secondWriter, before);
        secondWriter.Enqueue(before, "start", "throwing append");
        long after = 0;
        try
        {
            Wait(older.Entered, "throwing append did not start");
            secondWriter.Enqueue(before, "quit", "must be canceled on failure");
            secondWriter.EndSession(before);
            after = secondWriter.BeginSession("after");
            secondWriter.Enqueue(after, "start", "new session survived");
        }
        finally { older.Release.Set(); }
        Drain(secondWriter, after);
        Check(secondWriter.TryTakeError(out error) && error.Contains("IOException") && error.Contains("storage test fault"), "background exception hidden");
        Check(!secondWriter.ReadSnapshot(after).sessionFailed && secondWriter.ReadSnapshot(after).writeFailures == 1, "old exception poisoned new session");
        Check(older.Reports.Contains("new session survived") && !older.Reports.Contains("must be canceled on failure"), "failure cancellation/recovery order");
    }

    static void ConcurrentProducersAndWakeup()
    {
        var sink = new Sink { BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("concurrent");
        var failures = new List<Exception>();
        try
        {
            Wait(sink.Entered, "concurrent rotation");
            var threads = new Thread[8];
            for (int i = 0; i < threads.Length; i++)
            {
                int producer = i;
                threads[i] = new Thread(() => {
                    try
                    {
                        for (int j = 0; j < 2000; j++)
                            Check(writer.Enqueue(session, "frame-stall", producer + ":" + j), "concurrent enqueue rejected");
                    }
                    catch (Exception error) { lock (failures) failures.Add(error); }
                });
                threads[i].Start();
            }
            foreach (var thread in threads) Check(thread.Join(3000), "producer blocked on filesystem");
            Check(failures.Count == 0, "producer failed");
            var state = writer.ReadSnapshot(session);
            Check(state.pendingOperations == AarisDiagnosticWriter.Capacity &&
                state.discardedReports == 16000 - AarisDiagnosticWriter.Capacity, "concurrent bounded accounting");
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        for (int i = 0; i < 1000; i++)
        {
            Check(writer.Enqueue(session, "sample", "wake:" + i), "idle worker enqueue rejected");
            Drain(writer, session);
        }
        Check(sink.Reports.Contains("wake:999") && sink.maximumCalls == 1, "lost worker wakeup or overlapped append");
    }

    sealed class Deferred : AarisDiagnosticWriter.IReport
    {
        internal string payload;
        internal int calls;
        public string Encode()
        {
            Check(Thread.CurrentThread.ManagedThreadId != MainThread, "encoded in producer");
            Interlocked.Increment(ref calls);
            if (payload == null) throw new InvalidOperationException("encode fault");
            return payload;
        }
    }

    static void DeferredReports()
    {
        var sink = new Sink { BlockRotation = true };
        var writer = new AarisDiagnosticWriter(sink.Rotate, sink.Append);
        long session = writer.BeginSession("deferred");
        var canceled = new Deferred { payload = "obsolete" };
        var retained = new Deferred { payload = "last" };
        var oversized = new Deferred { payload = new string('x', AarisDiagnosticWriter.MaximumReportCharacters + 1) };
        try
        {
            Wait(sink.Entered, "rotation not reached");
            Check(writer.EnqueueSnapshot(session, "sample", canceled), "deferred sample rejected");
            Check(writer.EnqueueSnapshot(session, "quit", retained), "deferred quit rejected");
            Check(writer.ReadSnapshot(session).pendingEncodes == 2, "deferred count");
            writer.EndSession(session);
            session = writer.BeginSession("next");
            Check(writer.EnqueueSnapshot(session, "sample", oversized), "oversized snapshot not admitted");
            Check(writer.Enqueue(session, "sample", "next"), "following report rejected");
            Check(canceled.calls + retained.calls + oversized.calls == 0, "encoded before rotation");
        }
        finally { sink.Release.Set(); }
        Drain(writer, session);
        Check(canceled.calls == 0 && retained.calls == 1 && oversized.calls == 1, "deferred lifetime");
        Check(writer.ReadSnapshot(session).oversizedReports == 1, "deferred overflow lost");
        Check(sink.Reports.IndexOf("last") >= 0 && sink.Reports.IndexOf("last") < sink.Reports.IndexOf("next") &&
            !sink.Reports.Contains(oversized.payload), "deferred ordering or size limit");
        Check(writer.EnqueueSnapshot(session, "sample", new Deferred()), "failure probe rejected");
        Drain(writer, session);
        Check(writer.ReadSnapshot(session).sessionFailed && writer.TryTakeError(out var message) &&
            message.Contains("encode fault"), "serialization failure was hidden");
    }

    static void FileSink()
    {
        var sink = new AarisDiagnosticWriter.ReportFile();
        string path = Path.Combine(testRoot, "current-test.jsonl");
        Check(sink.Append(path, "missing") != null, "failed rotation was silently repaired");
        File.WriteAllText(path, "");
        string sample = "{\"match\":\"हिन्दी 🏁\",\"fps\":30}";
        Check(sink.Append(path, sample) == null && sink.Append(path, "{}") == null, "UTF8 append");
        string expected = sample + "\n{}\n";
        Check(File.ReadAllText(path) == expected &&
            File.ReadAllBytes(path).Length == System.Text.Encoding.UTF8.GetByteCount(expected),
            "non-ASCII, BOM or line boundaries");
        string largest = new string('界', AarisDiagnosticWriter.MaximumReportCharacters);
        Check(sink.Append(path, largest) == null && File.ReadAllText(path) == expected + largest + "\n",
            "maximum UTF8 payload");
        File.WriteAllText(path, new string('a', 256 * 1024));
        Check(sink.Append(path, "{}") == null && new FileInfo(path).Length == 256 * 1024 + 3,
            "exact limit must retain existing reports");
        Check(sink.Append(path, sample) == null && File.ReadAllText(path) == sample + "\n",
            "size rollover kept a stale suffix");

        // Compare equivalent complete file appends on this runtime. Both
        // sides close the file and leave the same newline after every call.
        string payload = Report(42, 5000);
        File.WriteAllText(path, "");
        for (int i = 0; i < 2; i++)
        {
            using (var stream = new StreamWriter(path, true)) { stream.Write(payload); stream.Write('\n'); }
            Check(sink.Append(path, payload) == null, "warm append");
        }
        const int repeats = 20;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < repeats; i++)
        {
            using (var stream = new StreamWriter(path, true)) { stream.Write(payload); stream.Write('\n'); }
        }
        long oldBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < repeats; i++)
            Check(sink.Append(path, payload) == null, "reused scratch");
        long newBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(File.ReadAllLines(path).Length == repeats * 2 + 4, "missing records across reuse");
        Check(newBytes < oldBytes, "no reduction in warmed append allocations");
        Console.WriteLine("SINK_BYTES_PER_APPEND stream=" + oldBytes / repeats + " reused=" + newBytes / repeats);
    }

    public static int Main(string[] args)
    {
        Check(args.Length == 1 && args[0].StartsWith("/tmp/"), "test artifacts must be under /tmp");
        testRoot = args[0];
        BlockedWriterIsBounded();
        LowerPriorityCannotEvictUrgent();
        TerminalReportsSurviveDestroy();
        RestartRotationAndCancellation();
        RapidRestartDoesNotRetainSessions();
        ErrorAndRecovery();
        FileSink();
        DeferredReports();
        ConcurrentProducersAndWakeup();
        Console.WriteLine("DIAGNOSTIC_WRITER_REGRESSION_PASS assertions=" + assertions);
        return 0;
    }
}
