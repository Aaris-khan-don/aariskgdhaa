#!/usr/bin/env python3
"""Exercise production rival/vehicle polling against the real Android gate."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]


class RequiredRivalAdmissionTests(unittest.TestCase):
    def test_population_presentation_and_required_poll_progress(self):
        result = subprocess.run(
            [sys.executable, str(ROOT / 'Tools/Validation/run_rival_admission_csharp.py')],
            cwd=ROOT, capture_output=True, text=True, timeout=120,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('RIVAL_ADMISSION_CHECKS=', result.stdout)
        self.assertIn('FAILURES=0', result.stdout)


if __name__ == '__main__':
    unittest.main()
