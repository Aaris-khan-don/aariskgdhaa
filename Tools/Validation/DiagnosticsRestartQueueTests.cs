using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// The runner inserts the production scheduling, backpressure, and IO bodies.
// This shell replaces only Unity's lifecycle/JSON capture and controls disk IO.
internal sealed class RuntimeWriter
{
    private string logPath;
    private Task<string> pendingLogWrite;
    private static string LatestReport;
    internal readonly List<string> Errors = new List<string>();
    internal Task<string> Pending { get { return pendingLogWrite; } }
    /* QUEUE_FIELDS */

    internal Task<string> Initialize(string path)
    {
        logPath = path;
        /* INITIALIZE_SCHEDULING */
        return pendingLogWrite;
    }

    internal void Record(string reason, string reportText)
    {
        LatestReport = reportText;
        /* RECORD_IO */
    }

    private void StopLogging(string error)
    {
        Errors.Add(error);
        logPath = null;
    }

    /* PRODUCTION_METHODS */
}

// Bind the exact production File calls to a real filesystem plus a controllable
// blocked append. No sleeps or arbitrary host frame-time assumptions are used.
internal static class File
{
    internal static int MainThreadId;
    internal static bool MainThreadIo;
    internal static DiskGate Gate;
    private static void ObserveThread()
    {
        if (Thread.CurrentThread.ManagedThreadId == MainThreadId) MainThreadIo = true;
    }
    internal static bool Exists(string path)
    {
        ObserveThread();
        return System.IO.File.Exists(path);
    }
    internal static void Copy(string source, string target, bool overwrite)
    {
        ObserveThread();
        System.IO.File.Copy(source, target, overwrite);
    }
    internal static void WriteAllText(string path, string text)
    {
        ObserveThread();
        System.IO.File.WriteAllText(path, text);
    }
    internal static void AppendAllText(string path, string text)
    {
        ObserveThread();
        DiskGate gate = Gate;
        if (gate != null && text == gate.Report + "\n")
        {
            gate.Entered.Set();
            if (!gate.Release.Wait(10000)) throw new IOException("Controlled writer release timed out");
            if (gate.Failure == 1) throw new IOException("injected-io-error");
            if (gate.Failure == 2) throw new InvalidOperationException("injected-worker-fault");
        }
        System.IO.File.AppendAllText(path, text);
    }
}

internal sealed class DiskGate : IDisposable
{
    internal readonly string Report;
    internal readonly int Failure;
    internal readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
    internal readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
    internal DiskGate(string report, int failure = 0) { Report = report; Failure = failure; }
    public void Dispose()
    {
        Release.Set();
        File.Gate = null;
        // A failure path may still be unwinding an asynchronous worker. These
        // two small test-only wait handles are reclaimed when the process exits.
    }
}

internal static class DiagnosticsRestartQueueTests
{
    private static int failures, checks;
    private static void Check(bool condition, string label)
    {
        ++checks;
        if (!condition) ++failures;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }
    private static string Wait(Task<string> task)
    {
        if (task == null || !task.Wait(10000)) throw new Exception("Worker completion timed out");
        return task.GetAwaiter().GetResult();
    }
    private static RuntimeWriter Start(string path, string report)
    {
        var writer = new RuntimeWriter();
        if (Wait(writer.Initialize(path)) != null) throw new Exception("Fixture initialization failed");
        writer.Record("start", report);
        if (Wait(writer.Pending) != null) throw new Exception("Fixture first append failed");
        return writer;
    }
    private static string Read(string path) { return System.IO.File.ReadAllText(path); }

    private static void RestartWhileOldAppendIsBlocked(string folder)
    {
        string path = Path.Combine(folder, "current.jsonl");
        var old = Start(path, "old-match-start");
        using (var gate = new DiskGate("old-match-delayed-report"))
        {
            File.Gate = gate;
            old.Record("pause", gate.Report);
            if (!gate.Entered.Wait(10000)) throw new Exception("Old writer did not enter gate");
            var next = new RuntimeWriter();
            Task<string> rotation = next.Initialize(path);

            // A continuation of the deliberately blocked old write remains in
            // WaitingForActivation; a standalone Task.Run cannot have that
            // state here. Complete the independent baseline rotation before
            // releasing the old append, giving its bug a deterministic order.
            bool waitsForOld = rotation.Status == TaskStatus.WaitingForActivation;
            if (!waitsForOld && Wait(rotation) != null) throw new Exception("Next fixture rotation failed");
            next.Record("start", "new-match-start");
            if (!waitsForOld && Wait(next.Pending) != null) throw new Exception("Next fixture append failed");
            Check(waitsForOld, "new rotation depends on previous scene's blocked append");

            gate.Release.Set();
            if (Wait(old.Pending) != null || Wait(next.Pending) != null)
                throw new Exception("Fixture append failed");
        }
        string current = Read(path);
        string previous = Read(Path.Combine(folder, "previous.jsonl"));
        Check(current == "new-match-start\n", "current file contains only the new match");
        Check(previous == "old-match-start\nold-match-delayed-report\n",
            "previous file includes the old match's delayed report in order");
    }

    private static void BackpressureAndUrgentOrdering(string folder)
    {
        string path = Path.Combine(folder, "current.jsonl");
        var owner = Start(path, "start");
        using (var gate = new DiskGate("blocked-pause"))
        {
            File.Gate = gate;
            owner.Record("pause", gate.Report);
            if (!gate.Entered.Wait(10000)) throw new Exception("Backpressure writer did not enter gate");
            Task<string> held = owner.Pending;
            for (int i = 0; i < 10000; ++i) owner.Record("sample", "discarded-periodic");
            Check(Object.ReferenceEquals(held, owner.Pending),
                "10000 periodic reports add no task while owner storage is pending");
            owner.Record("quit", "urgent-quit");
            Check(!Object.ReferenceEquals(held, owner.Pending), "urgent report remains queued without waiting for IO");
            gate.Release.Set();
            if (Wait(owner.Pending) != null) throw new Exception("Urgent append failed");
        }
        Check(Read(path) == "start\nblocked-pause\nurgent-quit\n", "urgent append ordering and periodic backpressure preserved");
    }

    private static void FailureBelongsToItsOwner(string folder, int failure)
    {
        string path = Path.Combine(folder, "current.jsonl");
        var old = Start(path, "old-start");
        using (var gate = new DiskGate("old-failing-report", failure))
        {
            File.Gate = gate;
            old.Record("pause", gate.Report);
            if (!gate.Entered.Wait(10000)) throw new Exception("Failing writer did not enter gate");
            var next = new RuntimeWriter();
            next.Initialize(path);
            // Put the new owner directly after the faulting worker, before
            // the old owner's continuation converts its fault into an error.
            old.Record("quit", "old-report-after-failure");
            next.Record("start", "new-start");
            gate.Release.Set();
            string oldError = Wait(old.Pending);
            string newError = Wait(next.Pending);
            old.Record("sample", "old-observe-error");
            next.Record("sample", "new-sample");
            if (Wait(next.Pending) != null) throw new Exception("New owner's later append failed");
            string expected = failure == 1 ? "injected-io-error" : "InvalidOperationException";
            Check(oldError != null && oldError.Contains(expected) && old.Errors.Count == 1 &&
                old.Errors[0].Contains(expected), "failure " + failure + " remains reported by its owner");
            Check(newError == null && next.Errors.Count == 0 && Read(path) == "new-start\nnew-sample\n",
                "failure " + failure + " does not poison a later scene's rotation or append");
            Check(!Read(Path.Combine(folder, "previous.jsonl")).Contains("old-report-after-failure"),
                "failure " + failure + " suppresses only the failed owner's subsequent append");
        }
    }

    private static void ThreeFileRestarts(string folder)
    {
        string path = Path.Combine(folder, "current.jsonl");
        for (int i = 0; i < 4; ++i) Start(path, "match-" + i);
        Check(Read(path) == "match-3\n", "three file-owner restarts retain the final current report");
        Check(Read(Path.Combine(folder, "previous.jsonl")) == "match-2\n",
            "three file-owner restarts rotate exactly the preceding match");
    }

    public static int Main(string[] args)
    {
        File.MainThreadId = Thread.CurrentThread.ManagedThreadId;
        try
        {
            RestartWhileOldAppendIsBlocked(Path.Combine(args[0], "restart"));
            BackpressureAndUrgentOrdering(Path.Combine(args[0], "backpressure"));
            FailureBelongsToItsOwner(Path.Combine(args[0], "io-error"), 1);
            FailureBelongsToItsOwner(Path.Combine(args[0], "worker-fault"), 2);
            ThreeFileRestarts(Path.Combine(args[0], "three-restarts"));
            Check(!File.MainThreadIo, "production file writes execute off the invoking thread");
        }
        catch (Exception e)
        {
            ++failures;
            Console.WriteLine("FAIL fixture exception: " + e);
        }
        finally
        {
            if (File.Gate != null) File.Gate.Release.Set();
        }
        Console.WriteLine("DIAGNOSTICS_QUEUE_CHECKS=" + checks + " FAILURES=" + failures);
        Console.WriteLine("Real C# scheduling and filesystem operations with controlled blocking/failure. " +
            "No Unity match lifecycle, Android storage latency, frame times, or GPU performance measured.");
        return failures == 0 ? 0 : 1;
    }
}
