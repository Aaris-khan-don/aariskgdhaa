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

    def test_android_startup_file_rotation_is_background(self):
        awake = self.text.split("private void Awake()", 1)[1].split(
            "private IEnumerator Start()", 1)[0]
        self.assertIn("QueueLogWrite(() => InitializeLogFile(initialPath))", awake)
        self.assertNotIn("Task.Run(", awake)
        self.assertNotIn("File.Copy(", awake)
        self.assertNotIn("File.WriteAllText(", awake)
        self.assertNotIn("Directory.CreateDirectory(", awake)

    def test_first_report_is_queued_after_initialize(self):
        record = self.text.split("private void Record(string reason)", 1)[1].split(
            "private static Task<string> QueueLogWrite(", 1)[0]
        self.assertIn('reason != "start")', record)
        self.assertNotIn('if (reason != "start")', record)
        self.assertIn("Task<string> previous = pendingLogWrite;", record)
        self.assertIn("pendingLogWrite = QueueLogWrite(() =>", record)
        self.assertIn("if (previous != null)", record)
        self.assertIn("if (previous.IsFaulted)", record)
        self.assertIn("if (previous.IsCanceled)", record)
        self.assertIn("if (previous.Result != null) return previous.Result;", record)
        self.assertIn("if (!pendingLogWrite.IsCompleted)", record)
        for reason in ("pause", "quit", "low-memory", "frame-stall", "start"):
            self.assertIn(f'reason != "{reason}"', record)

    def test_scene_file_work_shares_a_background_queue(self):
        queue = self.text.split(
            "private static Task<string> QueueLogWrite(Func<string> write)", 1)[1].split(
            "private static string InitializeLogFile(", 1)[0]
        self.assertIn("private static readonly object logWriteQueueLock", self.text)
        self.assertIn("private static Task logWriteQueueTail;", self.text)
        self.assertIn("lock (logWriteQueueLock)", queue)
        self.assertIn("Task.Run(write)", queue)
        self.assertIn("logWriteQueueTail.ContinueWith(completed =>", queue)
        self.assertIn("TaskScheduler.Default", queue)
        self.assertIn("logWriteQueueTail = queued;", queue)
        self.assertNotIn("ExecuteSynchronously", queue)
        self.assertNotIn(".Wait(", queue)
        self.assertNotIn(".GetResult(", queue)
        self.assertNotIn(".Result", queue)
        self.assertIn("if (completed.IsFaulted) _ = completed.Exception;", queue)
        self.assertIn("return write();", queue)

    def test_existing_stall_capture_preserved(self):
        self.assertIn('Record("frame-stall")', self.text)
        self.assertIn("dt >= 0.75f", self.text)
        self.assertIn("FrameTimingManager.CaptureFrameTimings()", self.text)

    def test_no_visual_changes(self):
        self.assertIn("private void ConfigureTerrainInstanceRenderer()", self.text)
        self.assertIn("private void ConfigureLowMemoryVegetation()", self.text)


if __name__ == "__main__":
    unittest.main()
