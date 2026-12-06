#!/usr/bin/env python3
"""Synthetic fixtures test the auditor; production evidence comes from Unity."""
import importlib.util
import io
import sys
import tempfile
import unittest
from unittest import mock
from pathlib import Path
from PIL import Image, ImageDraw

SOURCE = Path(__file__).with_name("check_native_pose_frame_evidence.py")
spec = importlib.util.spec_from_file_location("native_pose_evidence", SOURCE)
audit_module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audit_module)

COUNTS = audit_module.FRAME_COUNTS
STANCES = audit_module.EXPECTED_STANCES


def report_lines():
    data = ["REAL_UNITY_CAMERA_TEST", "EDITOR_ONLY_FIXED_SURVEY_LOCATION"]
    for name, count in COUNTS.items():
        for i in range(count):
            direction = i * 90 if name in (
                "01_Standing", "02_Crouch", "03_Prone") else 0
            data.append(
                "FRAME {} {} stance={} viewDegrees={} air=False pos=(0, 0, 0)"
                .format(name, i, STANCES[name], direction))
    data.extend([
        "LOW_STANCE_SPREAD stance=Crouching metres=0.341",
        "LOW_STANCE_SPREAD stance=Prone metres=0.523",
        "CROUCH_KNEE_ALIGNMENT leftLateral=0.005 rightLateral=0.003 kneeHeightDelta=0.045",
        "PRONE_KNEE_ALIGNMENT leftLateral=-0.115 rightLateral=0.010 kneeHeightDelta=0.091",
        "SETTLED_PRONE_CONTACT leftAnkle=0.088 rightAnkle=0.093 leftKnee=0.160 rightKnee=0.140",
        "MEASURE stance=Crouching footGap=0.035 meshMin=-3.149 meshMax=-1.213 meshGap=-0.491 skins=1",
        "MEASURE stance=Prone footGap=0.035 meshMin=-4.041 meshMax=-1.803 meshGap=-1.382 skins=1",
    ])
    common = {
        "LeftFoot": ((-0.2, 0, 0.0), 0.124),
        "RightFoot": ((0.2, 0, 0.0), 0.123),
        "Hips": ((0.0, 0, 0.0), 0.463),
        "Head": ((0.0, 0, 0.0), 1.109),
        "LeftHand": ((-0.2, 0, 0.0), 0.730),
        "RightHand": ((0.15, 0, 0.0), 0.720),
        "LeftUpperLeg": ((0, 0, 0), 0.395),
        "RightUpperLeg": ((0, 0, 0), 0.403),
        "LeftLowerLeg": ((0, 0, 0), 0.522),
        "RightLowerLeg": ((0, 0, 0), 0.476),
    }
    for stance in ("Crouching", "Prone"):
        for bone, (pos, height) in common.items():
            if stance == "Prone":
                height = {
                    "LeftFoot": 0.088, "RightFoot": 0.093,
                    "Hips": 0.185, "Head": 0.399,
                    "LeftHand": 0.275, "RightHand": 0.174,
                }.get(bone, 0.16)
            data.append("BONE stance={} id={} pos=({}, {}, {}) heightAboveTerrain={:.3f}".format(
                stance, bone, *pos, height))
    data.append("SUCCESS_16_ACTOR_MULTIANGLE_PORTRAITS")
    return data



def encoded_unit_image(index=0, size=(640, 720), clear=False, magenta=False):
    """Small generated *unit-test fixtures*, never native Unity evidence."""
    with Image.new("RGB", size, (28, 38, 48)) as image:
        if not clear:
            draw = ImageDraw.Draw(image)
            colors = ((185, 95, 55), (45, 175, 105), (75, 110, 215), (210, 175, 65))
            color = (255, 0, 255) if magenta else colors[index % 4]
            draw.rectangle((size[0] // 4, size[1] // 5,
                            size[0] * 3 // 4, size[1] * 4 // 5), fill=color)
            draw.rectangle((size[0] // 4 + index % 4 * 35, size[1] // 3,
                            size[0] // 4 + index % 4 * 35 + 25, size[1] * 3 // 4),
                           fill=(235, 230, 215))
        output = io.BytesIO()
        image.save(output, format="JPEG", quality=82)
        return output.getvalue()


class NativePoseEvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.encoded_fixtures = [encoded_unit_image(i) for i in range(4)]

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="aaris_native_pose_fixture_", dir="/tmp")
        self.directory = Path(self.temp.name)
        self.lines = report_lines()
        for name, count in COUNTS.items():
            for i in range(count):
                (self.directory / "{}_f{}.jpg".format(name, i)).write_bytes(
                    self.encoded_fixtures[i % 4])
        self.write_report()

    def tearDown(self):
        self.temp.cleanup()

    def write_report(self):
        (self.directory / "report.txt").write_text(
            "\n".join(self.lines) + "\n", encoding="utf-8")

    def check_rejected(self, expected_fragment):
        self.write_report()
        with self.assertRaises(audit_module.PoseEvidenceFailure) as fail:
            audit_module.audit_capture(self.directory)
        self.assertIn(expected_fragment, str(fail.exception))

    def test_good_bones_override_misleading_conservative_mesh_bounds(self):
        result = audit_module.audit_capture(self.directory)
        self.assertEqual(result["native_frame_count"], 16)
        self.assertEqual(result["status"], "PASS")
        self.assertEqual(len(result["bounds_not_clipping_proof"]), 2)
        self.assertEqual(result["stances"]["Prone"]["feet_clearance_metres"],
                         [0.088, 0.093])


    def test_missing_pillow_is_an_actionable_failure(self):
        with mock.patch.dict(sys.modules, {"PIL": None}):
            self.check_rejected("Pillow is required to decode native pose evidence")

    def test_decodable_clear_frame_is_rejected(self):
        (self.directory / "01_Standing_f0.jpg").write_bytes(encoded_unit_image(clear=True))
        self.check_rejected("no meaningful rendered foreground")

    def test_jpeg_envelope_without_encoded_pixels_is_rejected(self):
        (self.directory / "01_Standing_f0.jpg").write_bytes(
            b"\xff\xd8\xff" + b"\x01" * 4096 + b"\xff\xd9")
        self.check_rejected("cannot be decoded")

    def test_wrong_decoded_dimensions_are_rejected(self):
        (self.directory / "01_Standing_f0.jpg").write_bytes(encoded_unit_image(size=(720, 640)))
        self.check_rejected("dimensions must be 640x720")

    def test_shader_error_magenta_is_rejected(self):
        (self.directory / "01_Standing_f0.jpg").write_bytes(encoded_unit_image(magenta=True))
        self.check_rejected("shader-error magenta")

    def test_reused_nonblank_orbit_pixels_with_different_metadata_are_rejected(self):
        payload = self.encoded_fixtures[0]
        for i in range(4):
            comment = ("unit-only metadata %d" % i).encode("ascii")
            encoded = payload[:2] + b"\xff\xfe" + (len(comment) + 2).to_bytes(2, "big") + comment + payload[2:]
            (self.directory / "01_Standing_f{}.jpg".format(i)).write_bytes(encoded)
        self.check_rejected("Repeated decoded image")

    def test_small_pixel_stamp_cannot_fake_orbit_diversity(self):
        with Image.open(io.BytesIO(self.encoded_fixtures[0])) as decoded:
            image = decoded.convert("RGB")
        try:
            ImageDraw.Draw(image).rectangle((8, 8, 31, 31), fill=(225, 220, 210))
            image.save(self.directory / "01_Standing_f1.jpg", format="JPEG", quality=82)
        finally:
            image.close()
        self.check_rejected("do not meaningfully differ")

    def test_legitimate_cross_stage_standing_duplicate_is_allowed(self):
        payload = (self.directory / "01_Standing_f0.jpg").read_bytes()
        (self.directory / "04_Walk_f0.jpg").write_bytes(payload)
        result = audit_module.audit_capture(self.directory)
        self.assertEqual(result["status"], "PASS")
        self.assertEqual(len(result["image_pixels"]["four_angle_diversity"]), 3)

    def test_missing_jpeg_is_rejected(self):
        (self.directory / "03_Prone_f3.jpg").unlink()
        with self.assertRaises(audit_module.PoseEvidenceFailure):
            audit_module.audit_capture(self.directory)

    def test_truncated_jpeg_is_rejected(self):
        (self.directory / "02_Crouch_f1.jpg").write_bytes(b"\xff\xd8\xff\x00\xff\xd9")
        with self.assertRaises(audit_module.PoseEvidenceFailure):
            audit_module.audit_capture(self.directory)

    def test_wrong_orbit_angle_is_rejected(self):
        self.lines = [l.replace("03_Prone 1 stance=Prone viewDegrees=90",
                                "03_Prone 1 stance=Prone viewDegrees=180")
                      for l in self.lines]
        self.check_rejected("Incorrect orbit")

    def test_missing_frame_telemetry_is_rejected(self):
        self.lines = [l for l in self.lines if not l.startswith("FRAME 05_Sprint")]
        self.check_rejected("Missing native frame telemetry")

    def test_buried_feet_are_rejected(self):
        self.lines = [l.replace("stance=Prone id=LeftFoot pos=(-0.2, 0, 0.0) heightAboveTerrain=0.088",
                                "stance=Prone id=LeftFoot pos=(-0.2, 0, 0.0) heightAboveTerrain=-0.300")
                      for l in self.lines]
        self.check_rejected("Feet floating or buried")

    def test_knee_splay_is_rejected(self):
        self.lines = [l.replace("PRONE_KNEE_ALIGNMENT leftLateral=-0.115",
                                "PRONE_KNEE_ALIGNMENT leftLateral=-0.420")
                      for l in self.lines]
        self.check_rejected("Knee side offset")

    def test_bad_weapon_support_hand_span_is_rejected(self):
        self.lines = [l.replace(
            "stance=Prone id=RightHand pos=(0.15, 0, 0.0)",
            "stance=Prone id=RightHand pos=(1.5, 0, 0.0)")
            for l in self.lines]
        self.check_rejected("Hands detached/overlapping")

    def test_missing_settled_prone_sample_is_rejected(self):
        self.lines = [s for s in self.lines
                      if not s.startswith("SETTLED_PRONE_CONTACT ")]
        self.check_rejected("Missing settled prone contact sample")

    def test_settled_bones_override_early_prone_transition(self):
        self.lines.append(
            "BONE stance=Prone id=Hips pos=(0.0, 0.0, 0.0) "
            "heightAboveTerrain=0.180"
        )
        self.write_report()
        result = audit_module.audit_capture(self.directory)
        self.assertEqual(result["stances"]["Prone"]["pelvis_clearance_metres"], 0.180)

    def test_missing_real_capture_success_marker_is_rejected(self):
        self.lines.remove("SUCCESS_16_ACTOR_MULTIANGLE_PORTRAITS")
        self.check_rejected("success marker missing")


if __name__ == "__main__":
    unittest.main()
