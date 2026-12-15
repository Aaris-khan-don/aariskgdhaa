#!/usr/bin/env python3
"""Static regression guards for Android boot-file I/O (Unity 6)."""
from pathlib import Path
import unittest

SOURCE = (Path(__file__).resolve().parents[2] /
          "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs")


class AndroidStartupDiagnosticsTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.text = SOURCE.read_text(encoding="utf-8")
        cls.writer = SOURCE.with_name("AarisDiagnosticWriter.cs").read_text(encoding="utf-8")

    def test_android_startup_file_rotation_is_background(self):
        awake = self.text.split("private void Awake()", 1)[1].split(
            "private IEnumerator Start()", 1)[0]
        self.assertIn("diagnosticWriter.BeginSession(logPath)", awake)
        self.assertIn("ThreadPool.QueueUserWorkItem(worker)", self.writer)
        self.assertNotIn("File.Copy(", awake)
        self.assertNotIn("File.WriteAllText(", awake)
        self.assertNotIn("Directory.CreateDirectory(", awake)

    def test_first_report_is_queued_after_initialize(self):
        record = self.text.split("private void Record(string reason)", 1)[1]
        self.assertIn("diagnosticWriter.EnqueueSnapshot(diagnosticSession, reason, s)", record)
        self.assertIn("latestSnapshot = s;", record)
        self.assertNotIn("JsonUtility.ToJson(", record)
        self.assertNotIn("s.Encode()", record)
        self.assertIn("item.snapshot.Encode()", self.writer.split("private void Pump(", 1)[1])
        begin = self.writer.split("internal long BeginSession(", 1)[1].split(
            "internal bool Enqueue(", 1)[0]
        self.assertLess(begin.index("rotate = true"), begin.index("EnsureWorkerLocked()"))
        self.assertIn("item = queue[0];", self.writer)
        self.assertNotIn("ContinueWith", self.text)
        self.assertNotIn("GetAwaiter().GetResult()", record)

    def test_blocked_writer_has_bounded_retention_and_scene_cleanup(self):
        self.assertIn("new Work[Capacity]", self.writer)
        self.assertIn("report.Length > MaximumReportCharacters", self.writer)
        self.assertIn("queue[--count] = default;", self.writer)
        self.assertIn("diagnosticWriter.EndSession(diagnosticSession)", self.text)
        self.assertIn('reason == "pause" || reason == "quit"', self.writer)
        self.assertIn("discardedUrgentReports", self.writer)
        self.assertIn("diagnosticWriter.TryTakeError", self.text)

    def test_existing_stall_capture_preserved(self):
        self.assertIn('Record("frame-stall")', self.text)
        self.assertIn("dt >= 0.75f", self.text)
        self.assertIn("FrameTimingManager.CaptureFrameTimings()", self.text)

    def test_no_visual_changes(self):
        self.assertIn("private void ConfigureTerrainInstanceRenderer()", self.text)
        self.assertIn("private void ConfigureLowMemoryVegetation()", self.text)


if __name__ == "__main__":
    unittest.main()
