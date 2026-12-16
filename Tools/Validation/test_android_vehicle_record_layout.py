"""Guard the vehicle record shared by the Unity Editor and Android player."""
from pathlib import Path
import re
import unittest


class AndroidVehicleRecordLayoutTests(unittest.TestCase):
    def test_vehicle_deadline_is_transient_and_fields_are_platform_independent(self):
        root = Path(__file__).resolve().parents[2]
        source = (root / "Assets/AarisWorld/Scripts/AarisVehicleWorld.cs").read_text()
        record = re.search(r"\bclass AarisVehicleRecord\s*\{(.*?)\n    \}", source, re.S)
        self.assertIsNotNone(record)
        fields = record.group(1)
        self.assertNotRegex(fields, r"(?m)^\s*#\s*if\b")
        self.assertRegex(fields, r"\[NonSerialized\]\s+internal float residentModelDueAt\s*=\s*-1f;")
