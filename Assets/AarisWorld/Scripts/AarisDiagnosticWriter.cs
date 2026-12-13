using System;
using System.Globalization;
using System.Threading;

namespace Aaris.MapReview
{
    // Process-owned, bounded diagnostics I/O. No Unity objects or APIs may be
    // captured by this worker. In particular, a blocked Android filesystem must
    // never grow a continuation chain or hold a destroyed scene alive.
    internal sealed class AarisDiagnosticWriter
    {
        internal const int Capacity = 16;
        internal const int MaximumReportCharacters = 32 * 1024;

        internal struct Snapshot
        {
            internal int pendingOperations, pendingReportCharacters;
            internal bool workerRunning, sessionFailed;
            internal long discardedReports, discardedUrgentReports, oversizedReports;
            internal long canceledReports, canceledRotations, writeFailures;
        }

        private struct Work
        {
            internal long session;
            internal string path, report, reason;
            internal bool rotate;
        }

        private readonly object gate = new object();
        private readonly Work[] queue = new Work[Capacity];
        private readonly Func<string, string> initialize;
        private readonly Func<string, string, string> append;
        private readonly WaitCallback worker;
        private int count;
        private long activeSession, failedSession;
        private string activePath, pendingError;
        private bool accepting, workerRunning;
        private long discardedReports, discardedUrgentReports, oversizedReports;
        private long canceledReports, canceledRotations, writeFailures;
        private long lossVersion, reportedLossVersion, reportedLossSession;

        internal AarisDiagnosticWriter(Func<string, string> initialize,
            Func<string, string, string> append)
        {
            this.initialize = initialize ?? throw new ArgumentNullException(nameof(initialize));
            this.append = append ?? throw new ArgumentNullException(nameof(append));
            worker = Pump;
        }

        internal long BeginSession(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A log path is required", nameof(path));
            lock (gate)
            {
                activeSession++;
                activePath = path;
                accepting = true;
                // Keep terminal snapshots from the preceding scene, then rotate.
                // All writes, including an already-running old write, use this
                // same pump, so old data cannot land in the next match's file.
                CancelNonterminalLocked(0);
                PruneUnusedRotationsLocked();
                if (!MakeRoomLocked(4))
                    throw new InvalidOperationException("Diagnostics queue contains only rotations");
                queue[count++] = new Work { session = activeSession, path = path, rotate = true };
                EnsureWorkerLocked();
                return activeSession;
            }
        }

        internal bool Enqueue(long session, string reason, string report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            lock (gate)
            {
                if (!accepting || session != activeSession || failedSession == session) return false;
                if (report.Length > MaximumReportCharacters)
                {
                    DiscardLocked(reason);
                    oversizedReports++;
                    return false;
                }
                if (!MakeRoomLocked(Priority(reason)))
                {
                    DiscardLocked(reason);
                    return false;
                }
                queue[count++] = new Work {
                    session = session, path = activePath, report = report, reason = reason
                };
                EnsureWorkerLocked();
                return true;
            }
        }

        internal void EndSession(long session)
        {
            // Awake may fail before a component obtains a writer session.
            // Zero is an internal cancel-all sentinel, never a scene owner.
            if (session <= 0) return;
            lock (gate)
            {
                if (session == activeSession)
                {
                    accepting = false;
                    activePath = null;
                }
                // Pause/quit must be allowed to drain after OnDestroy. Other
                // queued work can be canceled without waiting for native I/O.
                CancelNonterminalLocked(session);
                PruneUnusedRotationsLocked();
            }
        }

        internal Snapshot ReadSnapshot(long session)
        {
            lock (gate)
            {
                int characters = 0;
                for (int i = 0; i < count; i++)
                    if (queue[i].report != null) characters += queue[i].report.Length;
                return new Snapshot {
                    pendingOperations = count, pendingReportCharacters = characters,
                    workerRunning = workerRunning, sessionFailed = failedSession == session,
                    discardedReports = discardedReports, discardedUrgentReports = discardedUrgentReports,
                    oversizedReports = oversizedReports, canceledReports = canceledReports,
                    canceledRotations = canceledRotations, writeFailures = writeFailures
                };
            }
        }

        internal bool TryTakeError(out string error)
        {
            lock (gate)
            {
                error = pendingError;
                pendingError = null;
                return error != null;
            }
        }

        private static bool Terminal(string reason) => reason == "pause" || reason == "quit";
        private static bool Urgent(string reason) => Terminal(reason) || reason == "start" ||
            reason == "low-memory" || reason == "frame-stall";
        private static int Priority(string reason) => Terminal(reason) ? 3 :
            reason == "start" ? 2 : Urgent(reason) ? 1 : 0;

        private void RemoveLocked(int index)
        {
            for (int i = index + 1; i < count; i++) queue[i - 1] = queue[i];
            queue[--count] = default;
        }

        private void DiscardLocked(string reason)
        {
            discardedReports++;
            if (Urgent(reason)) discardedUrgentReports++;
            lossVersion++;
        }

        private bool MakeRoomLocked(int incomingPriority)
        {
            if (count < Capacity) return true;
            // Preserve FIFO order for every retained report. Prefer dropping
            // periodic work, then older stalls, before terminal snapshots. A
            // lower-priority incoming sample cannot evict stronger evidence.
            int victim = -1;
            for (int priority = 0; priority <= Math.Min(3, incomingPriority) && victim < 0; priority++)
                for (int i = 0; i < count; i++)
                {
                    if (queue[i].rotate) continue;
                    if (Priority(queue[i].reason) != priority) continue;
                    victim = i;
                    break;
                }
            // Every retained old rotation has at least one terminal report;
            // only the current session can have a rotation without a report.
            if (victim < 0) return false;
            DiscardLocked(queue[victim].reason);
            RemoveLocked(victim);
            PruneUnusedRotationsLocked();
            return true;
        }

        private void CancelNonterminalLocked(long session)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                Work item = queue[i];
                if (item.rotate || (session != 0 && item.session != session) || Terminal(item.reason)) continue;
                canceledReports++;
                lossVersion++;
                RemoveLocked(i);
            }
        }

        private void PruneUnusedRotationsLocked()
        {
            for (int i = count - 1; i >= 0; i--)
            {
                Work item = queue[i];
                if (!item.rotate || (accepting && item.session == activeSession)) continue;
                bool hasReport = false;
                for (int j = i + 1; j < count; j++)
                    if (!queue[j].rotate && queue[j].session == item.session) { hasReport = true; break; }
                if (hasReport) continue;
                canceledRotations++;
                lossVersion++;
                RemoveLocked(i);
            }
        }

        private void EnsureWorkerLocked()
        {
            if (workerRunning || count == 0) return;
            workerRunning = true;
            try
            {
                if (ThreadPool.QueueUserWorkItem(worker)) return;
                FailLocked(activeSession, "ThreadPool rejected diagnostics worker");
            }
            catch (Exception error)
            {
                FailLocked(activeSession, error.GetType().Name + ": " + error.Message);
            }
            workerRunning = false;
        }

        private void FailLocked(long session, string error)
        {
            writeFailures++;
            lossVersion++;
            pendingError = error.Length <= 1024 ? error : error.Substring(0, 1024);
            if (session == activeSession)
            {
                failedSession = session;
                accepting = false;
                activePath = null;
            }
            // A failed rotation must not be followed by appends to a stale
            // file. Another session can still rotate and recover normally.
            for (int i = count - 1; i >= 0; i--)
            {
                if (queue[i].session != session) continue;
                if (queue[i].rotate) canceledRotations++; else canceledReports++;
                RemoveLocked(i);
            }
        }

        private string LossReportLocked(long session)
        {
            if (lossVersion == 0 || (reportedLossVersion == lossVersion && reportedLossSession == session))
                return null;
            reportedLossVersion = lossVersion;
            reportedLossSession = session;
            // A small control record preserves overload evidence even when the
            // last surviving report is quit and no future Unity frame runs.
            return string.Format(CultureInfo.InvariantCulture,
                "{{\"reason\":\"diagnostics-backlog\",\"writerSession\":{0}," +
                "\"discardedReports\":{1},\"discardedUrgentReports\":{2},\"oversizedReports\":{3}," +
                "\"canceledReports\":{4},\"canceledRotations\":{5},\"writeFailures\":{6}}}",
                session, discardedReports, discardedUrgentReports, oversizedReports,
                canceledReports, canceledRotations, writeFailures);
        }

        private void Pump(object unused)
        {
            while (true)
            {
                Work item;
                string lossReport;
                lock (gate)
                {
                    if (count == 0) { workerRunning = false; return; }
                    item = queue[0];
                    RemoveLocked(0);
                    lossReport = item.rotate ? null : LossReportLocked(item.session);
                }
                // Never hold the queue lock across filesystem calls. Android
                // may block either rotation or append for an arbitrary time.
                string error;
                try
                {
                    error = item.rotate ? initialize(item.path) :
                        lossReport == null ? null : append(item.path, lossReport);
                    if (error == null && !item.rotate) error = append(item.path, item.report);
                }
                catch (Exception exception)
                {
                    error = exception.GetType().Name + ": " + exception.Message;
                }
                if (error != null)
                    lock (gate) FailLocked(item.session, error);
            }
        }
    }
}
