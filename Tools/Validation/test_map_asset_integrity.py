"""Verify the actual map-asset integrity validator using Git/LFS fixtures in /tmp."""

import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
VALIDATOR_PATH = ROOT / "Tools/MapBuild/verify_lfs.py"
SPEC = importlib.util.spec_from_file_location("map_asset_integrity_validator", VALIDATOR_PATH)
validator = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(validator)

LFS = "Assets/AarisWorld/Lfs/native.asset"
DUPLICATE = "Assets/AarisWorld/Lfs/same content.png"
PLAIN = "Assets/AarisWorld/Props/ordinary.asset"
PNG = "Assets/AarisWorld/Props/ordinary.png"
TERRAIN = "Assets/TerrainDemoScene_URP/Terrain/Data/Terrain_1_1.asset"
LFS_DATA = b"\x00Unity native mesh\xff\x02\x00\x11"
PLAIN_DATA = b"%YAML 1.1\n--- !u!43 &4300000\nMesh:\n  m_Name: ordinary\n"
PNG_DATA = b"\x89PNG\r\n\x1a\n\xff\x00\xfe\x01binary ordinary Git bytes"
TERRAIN_DATA = b"\x00Native terrain\x05\xff\x00\x02"


def pointer(data):
    digest = hashlib.sha256(data).hexdigest()
    return ("version https://git-lfs.github.com/spec/v1\noid sha256:"
            + digest + "\nsize " + str(len(data)) + "\n").encode("ascii")


class ActualRepositoryTests(unittest.TestCase):
    def setUp(self):
        environment = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        environment.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)
        self.environment = patch.dict(os.environ, environment, clear=True)
        self.environment.start()
        self.addCleanup(self.environment.stop)
        temporary = tempfile.TemporaryDirectory(prefix="aaris-map-asset-fixture-", dir="/tmp")
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.git("-c", "init.templateDir=", "init", "--quiet")
        self.git("config", "user.name", "Local validator fixture")
        self.git("config", "user.email", "fixture@example.invalid")
        self.git("config", "core.attributesFile", os.devnull)
        self.git("config", "core.hooksPath", os.devnull)
        self.put_head(".gitattributes", (
            "* -text\nAssets/AarisWorld/Lfs/** filter=lfs diff=lfs merge=lfs -text\n"
            "Assets/TerrainDemoScene_URP/Terrain/Data/*.asset filter=lfs -text\n").encode())
        self.put_head(LFS, pointer(LFS_DATA))
        self.put_head(DUPLICATE, pointer(LFS_DATA))
        self.put_head(PLAIN, PLAIN_DATA)
        self.put_head(PNG, PNG_DATA)
        self.put_head(TERRAIN, pointer(TERRAIN_DATA))
        self.put_head("Assets/Other/ignored.asset", b"outside historical scope")
        self.commit()
        self.write(LFS, LFS_DATA)
        self.write(DUPLICATE, LFS_DATA)
        self.write(TERRAIN, TERRAIN_DATA)
        self.cache(LFS_DATA)
        self.cache(TERRAIN_DATA)

    def git(self, *args, data=None):
        result = subprocess.run(["git", "-C", str(self.root), *args], input=data,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
        if result.returncode:
            self.fail("Fixture Git command failed: " + " ".join(args)
                      + "\n" + result.stderr.decode("utf-8", "replace"))
        return result.stdout

    def write(self, relative, data):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def put_head(self, relative, data, mode="100644"):
        self.write(relative, data)
        oid = self.git("hash-object", "-w", "--stdin", data=data).decode().strip()
        self.git("update-index", "--add", "--cacheinfo", mode, oid, relative)

    def commit(self):
        self.git("commit", "--quiet", "--allow-empty", "-m", "Controlled validation fixture")

    def change_committed_bytes(self, relative, data, mode="100644"):
        working = (self.root / relative).read_bytes()
        self.put_head(relative, data, mode=mode)
        self.commit()
        self.write(relative, working)

    def cache(self, data, storage=None):
        digest = hashlib.sha256(data).hexdigest()
        directory = storage or self.root / ".git/lfs"
        path = directory / "objects" / digest[:2] / digest[2:4] / digest
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def rejects(self, phrase=None):
        with self.assertRaises(validator.VerificationError) as caught:
            validator.verify(self.root)
        if phrase:
            self.assertIn(phrase, str(caught.exception))

    def test_mixed_storage_all_paths_and_distinct_cache_counts(self):
        result = validator.verify(self.root)
        self.assertEqual(result["status"], "passed")
        self.assertEqual(result["verified_tracked_paths"], 5)
        self.assertEqual(result["verified_new_lfs_objects"], 3)
        self.assertEqual(result["verified_distinct_lfs_objects"], 2)
        self.assertEqual(result["verified_ordinary_git_paths"], 2)
        self.assertEqual(result["verified_lfs_payload_bytes"], 2 * len(LFS_DATA) + len(TERRAIN_DATA))
        self.assertEqual(result["verified_lfs_cache_bytes"], len(LFS_DATA) + len(TERRAIN_DATA))
        self.assertEqual(result["verified_ordinary_git_bytes"], len(PLAIN_DATA) + len(PNG_DATA))
        self.assertIn("paths, not distinct OIDs", result["legacy_count_semantics"])


    def test_full_validation_does_not_modify_assets_index_or_config(self):
        files = [p for p in self.root.rglob("*") if p.is_file() and ".git" not in p.relative_to(self.root).parts]
        files += [self.root / ".git/index", self.root / ".git/config"]
        before = {str(p): (p.read_bytes(), p.stat().st_mtime_ns) for p in files}
        validator.verify(self.root)
        after = {str(p): (p.read_bytes(), p.stat().st_mtime_ns) for p in files}
        self.assertEqual(before, after)

    def test_missing_tracked_lfs_file_cannot_vanish_from_glob(self):
        (self.root / LFS).unlink()
        self.rejects("Missing file")

    def test_missing_tracked_ordinary_file_cannot_vanish_from_glob(self):
        (self.root / PLAIN).unlink()
        self.rejects("Missing file")

    def test_lfs_same_length_corruption_fails(self):
        self.write(LFS, bytes([LFS_DATA[0] ^ 1]) + LFS_DATA[1:])
        self.rejects("Hydrated LFS bytes differ")

    def test_lfs_truncation_fails(self):
        self.write(LFS, LFS_DATA[:-1])
        self.rejects("Hydrated LFS bytes differ")

    def test_duplicate_oid_still_checks_each_working_path(self):
        self.write(DUPLICATE, LFS_DATA[:-1] + b"!")
        self.rejects("Hydrated LFS bytes differ")

    def test_plain_same_length_corruption_fails(self):
        self.write(PLAIN, PLAIN_DATA[:-1] + b"!")
        self.rejects("Ordinary Git bytes differ")

    def test_plain_truncation_fails(self):
        self.write(PNG, PNG_DATA[:-1])
        self.rejects("Ordinary Git bytes differ")

    def test_ordinary_file_replacement_after_open_fails(self):
        # The descriptor opened for comparison still contains correct HEAD bytes.
        # Replacing its path must not certify the corrupt new regular file.
        oid = self.git("rev-parse", "HEAD:" + PLAIN).decode().strip()
        real_popen = subprocess.Popen
        replaced = []
        path = self.root / PLAIN
        corrupt = b"!" * len(PLAIN_DATA)

        class ReplacingRead:
            def __init__(self, stream):
                self.stream = stream

            def read(inner, count=-1):
                if not replaced:
                    path.rename(self.root / "opened-ordinary-snapshot")
                    path.write_bytes(corrupt)
                    replaced.append(True)
                return inner.stream.read(count)

            def __getattr__(self, name):
                return getattr(self.stream, name)

        def launch(command, *args, **kwargs):
            process = real_popen(command, *args, **kwargs)
            if command[-3:] == ["cat-file", "blob", oid]:
                process.stdout = ReplacingRead(process.stdout)
            return process

        with patch.object(validator.subprocess, "Popen", side_effect=launch):
            self.rejects("File changed during verification")
        self.assertEqual(replaced, [True])
        self.assertEqual(path.read_bytes(), corrupt)

    def test_unhydrated_working_pointer_fails(self):
        self.write(LFS, pointer(LFS_DATA))
        self.rejects("not hydrated native bytes")

    def test_malformed_lfs_head_pointers_fail(self):
        valid = pointer(LFS_DATA)
        mutations = {
            "unknown_version": valid.replace(b"spec/v1", b"spec/v2"),
            "upper_case_oid": valid.replace(hashlib.sha256(LFS_DATA).hexdigest().encode(),
                                             hashlib.sha256(LFS_DATA).hexdigest().upper().encode()),
            "missing_newline": valid[:-1],
            "extra_field": valid + b"extension unknown\n",
            "crlf": valid.replace(b"\n", b"\r\n"),
            "negative_size": valid.replace(b"size ", b"size -"),
            "leading_zero_size": valid.replace(b"size ", b"size 0"),
            "missing_oid": valid.replace(b"oid sha256:", b"oid: "),
            "oversized": valid + b"!" * validator.POINTER_LIMIT,
        }
        for name, malformed in mutations.items():
            with self.subTest(name=name):
                self.change_committed_bytes(LFS, malformed)
                self.rejects("Malformed committed LFS pointer")

    def test_lfs_attribute_with_raw_head_asset_fails(self):
        self.change_committed_bytes(LFS, LFS_DATA)
        self.rejects("Malformed committed LFS pointer")

    def test_plain_attribute_with_pointer_head_cannot_pass_as_native(self):
        self.change_committed_bytes(PLAIN, pointer(PLAIN_DATA))
        self.rejects("Ordinary Git bytes differ")

    def test_plain_committed_and_working_pointer_both_fail(self):
        self.put_head(PLAIN, pointer(PLAIN_DATA))
        self.commit()
        self.rejects("not hydrated native bytes")

    def test_plain_damaged_pointer_header_fails_even_if_exact_head(self):
        self.put_head(PLAIN, pointer(PLAIN_DATA).split(b"\n", 1)[1])
        self.commit()
        self.rejects("not hydrated native bytes")

    def test_missing_cache_fails_despite_healthy_working_bytes(self):
        self.cache(LFS_DATA).unlink()
        self.rejects("Missing file")

    def test_same_length_corrupt_cache_fails(self):
        self.cache(LFS_DATA).write_bytes(LFS_DATA[:-1] + b"!")
        self.rejects("LFS cache bytes differ")

    def test_truncated_cache_fails(self):
        self.cache(LFS_DATA).write_bytes(LFS_DATA[:-1])
        self.rejects("LFS cache bytes differ")

    def test_pointer_in_cache_fails(self):
        self.cache(LFS_DATA).write_bytes(pointer(LFS_DATA))
        self.rejects("LFS cache bytes differ")

    def test_cache_symlink_fails_even_when_target_bytes_are_correct(self):
        cached = self.cache(LFS_DATA)
        cached.unlink()
        cached.symlink_to(self.root / LFS)
        self.rejects("Not a regular file")

    def test_working_symlink_fails_even_when_target_bytes_are_correct(self):
        for relative, data in ((LFS, LFS_DATA), (PLAIN, PLAIN_DATA)):
            with self.subTest(path=relative):
                target = self.write("outside.asset", data)
                path = self.root / relative
                path.unlink()
                path.symlink_to(target)
                self.rejects("Not a regular file")
                path.unlink()
                path.write_bytes(data)

    def test_working_parent_symlink_fails(self):
        old = self.root / "Assets/AarisWorld/Lfs"
        moved = self.root / "moved-lfs"
        old.rename(moved)
        old.symlink_to(moved, target_is_directory=True)
        self.rejects("Not a regular directory")

    def test_fifo_is_rejected_before_open(self):
        path = self.root / LFS
        path.unlink()
        os.mkfifo(path)
        self.rejects("Not a regular file")

    def test_committed_symlink_mode_fails_even_with_regular_working_file(self):
        self.change_committed_bytes(PLAIN, PLAIN_DATA, mode="120000")
        self.rejects("Committed asset is not a regular blob")

    def test_untracked_asset_fails(self):
        self.write("Assets/AarisWorld/Props/untracked.asset", b"untracked")
        self.rejects("Uncommitted asset")

    def test_ignored_untracked_asset_still_fails(self):
        self.write(".gitignore", "Assets/AarisWorld/Props/ignored.asset\n".encode())
        self.write("Assets/AarisWorld/Props/ignored.asset", b"ignored")
        self.rejects("Uncommitted asset")

    def test_extra_asset_named_directory_fails(self):
        (self.root / "Assets/AarisWorld/Props/extra.asset").mkdir()
        self.rejects("Uncommitted asset")

    def test_working_attribute_override_cannot_reclassify_lfs(self):
        with (self.root / ".gitattributes").open("ab") as stream:
            stream.write((LFS + " -filter\n").encode())
        self.rejects("Working attributes differ from HEAD")

    def test_info_attribute_override_cannot_reclassify_lfs(self):
        self.write(".git/info/attributes", (LFS + " -filter\n").encode())
        self.rejects("Working attributes differ from HEAD")

    def test_global_attribute_override_cannot_reclassify_plain(self):
        override = self.write("global-attributes", (PLAIN + " filter=lfs\n").encode())
        self.git("config", "core.attributesFile", str(override))
        self.rejects("Working attributes differ from HEAD")

    def test_nested_committed_attributes_are_honored(self):
        path = "Assets/AarisWorld/Nested/native.asset"
        payload = b"\x00nested native payload"
        self.put_head("Assets/AarisWorld/Nested/.gitattributes", b"*.asset filter=lfs -text\n")
        self.put_head(path, pointer(payload))
        self.commit()
        self.write(path, payload)
        self.cache(payload)
        result = validator.verify(self.root)
        self.assertEqual(result["verified_new_lfs_objects"], 4)
        self.assertEqual(result["verified_tracked_paths"], 6)

    def test_custom_lfs_storage_is_resolved_by_git_lfs(self):
        storage = self.root / "custom-cache"
        self.git("config", "lfs.storage", str(storage))
        self.cache(LFS_DATA, storage=storage)
        self.cache(TERRAIN_DATA, storage=storage)
        # Remove defaults so an incorrect hard-coded .git/lfs path cannot pass.
        self.cache(LFS_DATA).unlink()
        self.cache(TERRAIN_DATA).unlink()
        self.assertEqual(validator.verify(self.root)["verified_distinct_lfs_objects"], 2)

    def test_empty_hydrated_payload_has_real_zero_byte_cache(self):
        self.put_head(LFS, pointer(b""))
        self.commit()
        self.write(LFS, b"")
        self.cache(b"")
        self.assertEqual(validator.verify(self.root)["verified_new_lfs_objects"], 3)

    def test_outside_historical_scope_does_not_expand_or_reduce_counts(self):
        self.write("Assets/Other/ignored.asset", b"outside changed")
        self.write("Assets/TerrainDemoScene_URP/Terrain/Data/Subdirectory/ignored.asset", b"nested outside scope")
        self.assertEqual(validator.verify(self.root)["verified_tracked_paths"], 5)

    def test_cli_reports_structured_failure_and_nonzero_status(self):
        self.write(PNG, PNG_DATA[:-1])
        result = subprocess.run([sys.executable, "-B", str(VALIDATOR_PATH), "--root", str(self.root)],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
        self.assertEqual(result.returncode, 1)
        self.assertEqual(json.loads(result.stdout)["status"], "failed")
        self.assertIn("Ordinary Git bytes differ", json.loads(result.stdout)["error"])
        self.assertEqual(result.stderr, b"")

    def test_empty_scope_fails_instead_of_vacuous_success(self):
        for relative in (LFS, DUPLICATE, PLAIN, PNG, TERRAIN):
            self.git("update-index", "--force-remove", relative)
            (self.root / relative).unlink()
        self.commit()
        self.rejects("No committed assets")


if __name__ == "__main__":
    unittest.main(verbosity=2)
