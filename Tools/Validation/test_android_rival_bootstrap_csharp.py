#!/usr/bin/env python3
"""Exercise the production landed rival bootstrap against the real Android gate."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]


class RequiredRivalBootstrapTests(unittest.TestCase):
    def test_landed_bootstrap_progress_and_native_authority_fences(self):
        result = subprocess.run(
            [sys.executable, str(ROOT / 'Tools/Validation/run_rival_bootstrap_csharp.py')],
            cwd=ROOT, capture_output=True, text=True, timeout=150,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('RIVAL_BOOTSTRAP_CHECKS=', result.stdout)
        self.assertIn('FAILURES=0', result.stdout)


if __name__ == '__main__':
    unittest.main()
