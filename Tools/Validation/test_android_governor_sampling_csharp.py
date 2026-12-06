#!/usr/bin/env python3
"""Execute actual governor timing/policy under persistent diagnostic denial."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]


class AndroidGovernorSamplingTests(unittest.TestCase):
    def test_numeric_governor_progress_and_policy_boundaries(self):
        result = subprocess.run(
            [sys.executable, str(ROOT / 'Tools/Validation/run_governor_sampling_csharp.py')],
            cwd=ROOT, text=True, capture_output=True, timeout=120,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('GOVERNOR_SAMPLING_CHECKS=', result.stdout)
        self.assertIn('FAILURES=0', result.stdout)


if __name__ == '__main__':
    unittest.main()
