#!/usr/bin/env python3
"""Static regression: Android diagnostics must not synchronously query PSS.

No Android runtime or Unity compilation is simulated by this test.
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
runtime = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs").read_text(encoding="utf-8")
record = runtime.split("private void Record(string reason)", 1)[1].split(
    "private static Task<string> QueueLogWrite(", 1
)[0]
queue = runtime.split("private static Task<string> QueueLogWrite(Func<string> write)", 1)[1].split(
    "private static string InitializeLogFile(", 1
)[0]

# A kernel PSS request can block the game thread during launch, pause or LMK.
assert 'new AndroidJavaClass("android.os.Debug")' not in runtime
assert "s.androidPssKB = -1;" in record
assert "unityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong()" in record
assert "unityReservedBytes = Profiler.GetTotalReservedMemoryLong()" in record

# Preserve the latest merged background diagnostic queue and ordered launch log.
assert "QueueLogWrite(() => InitializeLogFile(initialPath))" in runtime
assert "Task<string> previous = pendingLogWrite;" in record
assert "pendingLogWrite = QueueLogWrite(() =>" in record
assert "if (previous != null)" in record
assert "if (previous.Result != null) return previous.Result;" in record
assert "if (!pendingLogWrite.IsCompleted)" in record
assert "private static Task logWriteQueueTail;" in runtime
assert "lock (logWriteQueueLock)" in queue
assert "Task.Run(write)" in queue
assert "logWriteQueueTail.ContinueWith(completed =>" in queue
assert "TaskScheduler.Default" in queue
assert "logWriteQueueTail = queued;" in queue

# No change to terrain quality, scene/foliage density or dynamic render policy.
assert "ConfigureTerrainInstanceRenderer();" in runtime
assert "ConfigureAndroidQuality();" in runtime
print("ANDROID_PSS_MAIN_THREAD_STATIC_PASS")
