#!/usr/bin/env python3
"""Static regression: Android diagnostics must not synchronously query PSS.

No Android runtime or Unity compilation is simulated by this test.
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
runtime = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs").read_text(encoding="utf-8")
writer = (ROOT / "Assets/AarisWorld/Scripts/AarisDiagnosticWriter.cs").read_text(encoding="utf-8")
record = runtime.split("private void Record(string reason)", 1)[1].split(
    "private static string InitializeLogFile(", 1
)[0]

# A kernel PSS request can block the game thread during launch, pause or LMK.
assert 'new AndroidJavaClass("android.os.Debug")' not in runtime
assert "s.androidPssKB = -1;" in record
assert "unityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong()" in record
assert "unityReservedBytes = Profiler.GetTotalReservedMemoryLong()" in record

# Preserve background rotation and ordered launch logs with a bounded queue.
# Blocked-I/O behavior is exercised by the standalone production-helper driver;
# these guards verify that the Android runtime actually wires that helper in.
assert "new AarisDiagnosticWriter(InitializeLogFile, AppendReport)" in runtime
assert "diagnosticWriter.BeginSession(logPath)" in runtime
assert "diagnosticWriter.EnqueueSnapshot(diagnosticSession, reason, s)" in record
assert "JsonUtility.ToJson(" not in record and ".Encode()" not in record
assert "diagnosticWriter.EndSession(diagnosticSession)" in runtime
assert "ThreadPool.QueueUserWorkItem(worker)" in writer
assert "new Work[Capacity]" in writer
assert "MaximumReportCharacters" in writer
assert "ContinueWith" not in runtime
assert "GetAwaiter().GetResult()" not in record
assert "diagnosticWriterDiscardedUrgentReports" in record

# No change to terrain quality, scene/foliage density or dynamic render policy.
assert "ConfigureTerrainInstanceRenderer();" in runtime
assert "ConfigureAndroidQuality();" in runtime
print("ANDROID_PSS_MAIN_THREAD_STATIC_PASS")
