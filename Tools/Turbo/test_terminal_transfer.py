#!/usr/bin/env python3
"""Local Git/filesystem/CLI regression tests; no accounts or network."""
from __future__ import annotations

import base64
import contextlib
import copy
import io
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import terminal_transfer as transfer


class TransferTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.workspace = Path(self.temp.name)
        self.project = self.workspace / "project"
        self.project.mkdir()
        subprocess.run(["git", "init", "-q", str(self.project)], check=True)
        self.patch = patch.object(transfer, "WORKSPACE_ROOT", self.workspace)
        self.patch.start()
        self.root = self.project / ".git/aaris-terminal"

    def tearDown(self):
        self.patch.stop()
        self.temp.cleanup()

    def error(self, code, function, *args, **kwargs):
        with self.assertRaises(transfer.TransferError) as caught:
            function(*args, **kwargs)
        self.assertEqual(caught.exception.code, code)

    def begin(self, data, kind="python"):
        plan = transfer.plan_bytes(data, kind)
        with transfer.Store(self.project) as store:
            store.begin(plan["metadata"], plan["transfer_id"])
        return plan

    def upload(self, data, kind="python"):
        plan = self.begin(data, kind)
        with transfer.Store(self.project) as store:
            for index, start in enumerate(range(0, len(data), transfer.CHUNK_BYTES)):
                piece = data[start:start + transfer.CHUNK_BYTES]
                store.put(plan["transfer_id"], index, transfer.sha256(piece), piece)
        return plan

    def writer(self, kind="python"):
        plan = transfer.writer_plan(kind)
        with transfer.Store(self.project) as store:
            opened = store.writer_begin(plan["writer_id"], plan["metadata"])
        return plan, opened

    def writer_path(self, plan):
        return self.root / "writers" / plan["writer_id"]

    def transfer_path(self, plan):
        return self.root / "transfers" / plan["transfer_id"]

    def test_known_file_partial_status_resume_and_idempotent_chunk(self):
        data = b"# reviewed bytes\n" * 1900
        plan = self.begin(data)
        ident = plan["transfer_id"]
        with transfer.Store(self.project) as store:
            self.assertEqual(store.status(ident)["missing"], [0, 1, 2, 3])
            chunk = data[:transfer.CHUNK_BYTES]
            self.assertFalse(store.put(ident, 0, transfer.sha256(chunk), chunk)["replayed"])
            part = self.transfer_path(plan) / "parts/000000.part"
            before = (part.stat().st_ino, part.read_bytes())
            self.assertTrue(store.put(ident, 0, transfer.sha256(chunk), chunk)["replayed"])
            self.assertEqual((part.stat().st_ino, part.read_bytes()), before)
            self.assertEqual(store.status(ident)["missing"], [1, 2, 3])
            self.error("TRANSFER_MISSING_CHUNKS", store.finalize, ident)
        with transfer.Store(self.project) as store:
            for index in store.status(ident)["missing"]:
                piece = data[index * transfer.CHUNK_BYTES:(index + 1) * transfer.CHUNK_BYTES]
                store.put(ident, index, transfer.sha256(piece), piece)
            ready = store.finalize(ident)
            self.assertEqual(ready["state"], "READY")
            self.assertEqual(store.finalize(ident), ready)
        artifact = Path(ready["artifact"])
        self.assertEqual(artifact.read_bytes(), data)
        self.assertEqual(stat.S_IMODE(artifact.stat().st_mode), 0o600)
        self.assertEqual(artifact.stat().st_nlink, 1)

    def test_metadata_conflict_and_different_chunk_do_not_overwrite(self):
        data = b"a" * transfer.CHUNK_BYTES
        plan = self.upload(data)
        directory = self.transfer_path(plan)
        before = (directory / "parts/000000.part").read_bytes()
        changed_meta = {**plan["metadata"], "kind": "patch"}
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_METADATA_CONFLICT", store.begin, changed_meta, plan["transfer_id"])
            other = b"b" * len(data)
            self.error("TRANSFER_CHUNK_CONFLICT", store.put, plan["transfer_id"], 0, transfer.sha256(other), other)
            self.error("TRANSFER_CHUNK_HASH_MISMATCH", store.put, plan["transfer_id"], 0, "0" * 64, data)
        self.assertEqual((directory / "parts/000000.part").read_bytes(), before)

    def test_corrupt_part_reported_and_whole_hash_is_independent(self):
        plan = self.upload(b"original\n")
        part = self.transfer_path(plan) / "parts/000000.part"
        part.write_bytes(part.read_bytes()[:-1] + b"!")
        with transfer.Store(self.project) as store:
            self.assertEqual(store.status(plan["transfer_id"])["corrupt"], [0])
            self.error("TRANSFER_CHUNK_CORRUPT", store.finalize, plan["transfer_id"])
        # A valid per-part hash still cannot substitute different whole bytes.
        wrong = b"modified\n"
        part.write_bytes(transfer.sha256(wrong).encode() + b"\n" + wrong)
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_HASH_MISMATCH", store.finalize, plan["transfer_id"])
        self.assertFalse((self.transfer_path(plan) / "payload.py").exists())
        self.assertFalse((self.transfer_path(plan) / "complete.json").exists())

    def test_existing_wrong_destination_is_preserved(self):
        plan = self.upload(b"print('reviewed')\n")
        artifact = self.transfer_path(plan) / "payload.py"
        artifact.write_bytes(b"unrelated existing bytes")
        artifact.chmod(0o600)
        before = (artifact.stat().st_ino, artifact.read_bytes())
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_PAYLOAD_CONFLICT", store.finalize, plan["transfer_id"])
        self.assertEqual((artifact.stat().st_ino, artifact.read_bytes()), before)

    def test_rename_race_never_replaces_other_writer_file(self):
        plan = self.upload(b"verified\n", "data")
        artifact = self.transfer_path(plan) / "payload.bin"
        original = transfer._rename_new
        def race(directory, source, destination):
            if destination == "payload.bin":
                artifact.write_bytes(b"introduced by another writer")
                artifact.chmod(0o600)
            return original(directory, source, destination)
        with transfer.Store(self.project) as store, patch.object(transfer, "_rename_new", side_effect=race):
            self.error("TRANSFER_DESTINATION_EXISTS", store.finalize, plan["transfer_id"])
        self.assertEqual(artifact.read_bytes(), b"introduced by another writer")

    def test_interrupted_finalize_retains_parts_and_retry_finishes(self):
        data = b"line\n" * 2200
        plan = self.upload(data)
        original = transfer._publish
        def interrupt(directory, name, writer):
            if name == "complete.json":
                raise InterruptedError()
            return original(directory, name, writer)
        with transfer.Store(self.project) as store, patch.object(transfer, "_publish", side_effect=interrupt):
            with self.assertRaises(InterruptedError):
                store.finalize(plan["transfer_id"])
        artifact = self.transfer_path(plan) / "payload.py"
        inode = artifact.stat().st_ino
        with transfer.Store(self.project) as store:
            self.assertEqual(store.status(plan["transfer_id"])["state"], "STAGED")
            self.assertEqual(store.finalize(plan["transfer_id"])["state"], "READY")
        self.assertEqual(artifact.stat().st_ino, inode)
        self.assertEqual(artifact.read_bytes(), data)

    def test_symlink_hardlink_and_mode_drift_refused(self):
        for mode in ("symlink", "hardlink", "permissions"):
            with self.subTest(mode=mode):
                plan = self.upload(mode.encode())
                part = self.transfer_path(plan) / "parts/000000.part"
                target = self.workspace / (mode + "-target")
                if mode == "symlink":
                    part.rename(target)
                    part.symlink_to(target)
                elif mode == "hardlink":
                    os.link(part, target)
                else:
                    part.chmod(0o660)
                before = target.read_bytes() if target.exists() else part.read_bytes()
                with transfer.Store(self.project) as store:
                    self.error("TRANSFER_UNSAFE_FILE", store.finalize, plan["transfer_id"])
                self.assertEqual(target.read_bytes() if target.exists() else part.read_bytes(), before)

    def test_private_parent_symlink_path_traversal_and_lock_refused(self):
        plan = self.begin(b"safe")
        parts = self.transfer_path(plan) / "parts"
        parts.rename(parts.with_name("original-parts"))
        parts.symlink_to(parts.with_name("original-parts"), target_is_directory=True)
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_UNSAFE_PATH", store.status, plan["transfer_id"])
            self.error("TRANSFER_INVALID_ID", store.status, "../escape")
            self.error("TRANSFER_BUSY", transfer.Store, self.project)
        other = self.workspace / "alias"
        other.symlink_to(self.project, target_is_directory=True)
        self.error("TRANSFER_UNSAFE_PATH", transfer.Store, other)

    def test_artifact_fresh_integrity_and_verified_bytes_not_reopened(self):
        marker = self.workspace / "ran"
        source = ("from pathlib import Path\nPath(" + repr(str(marker)) + ").write_text('good')\n").encode()
        plan = self.upload(source)
        with transfer.Store(self.project) as store:
            ready = store.finalize(plan["transfer_id"])
            self.assertFalse(marker.exists())
            path, verified = store.verified_python(plan["transfer_id"], plan["metadata"]["sha256"])
        path.write_bytes(b"raise RuntimeError('wrong replaced bytes')\n")
        exec(compile(verified, str(path), "exec"), {"__name__": "__main__"})
        self.assertEqual(marker.read_text(), "good")
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_PAYLOAD_CONFLICT", store.verified_python, plan["transfer_id"], plan["metadata"]["sha256"])
        self.assertTrue(transfer.execute_argv("helper.py", self.project, plan, ready))

    def test_patch_and_empty_data_finalize_only_stage_bytes(self):
        for data, kind in ((b"", "data"), (b"print('must not execute')\n", "patch")):
            with self.subTest(kind=kind):
                plan = self.upload(data, kind)
                with transfer.Store(self.project) as store:
                    ready = store.finalize(plan["transfer_id"])
                    self.assertEqual(Path(ready["artifact"]).read_bytes(), data)
                    self.error("TRANSFER_NOT_FINALIZED_PYTHON", store.verified_python,
                               plan["transfer_id"], plan["metadata"]["sha256"])
                self.error("TRANSFER_NOT_FINALIZED_PYTHON", transfer.execute_argv, "helper.py", self.project, plan, ready)

    def test_writer_open_append_replay_resume_save_and_separate_run(self):
        marker = self.workspace / "writer-ran"
        source = ("# " + "हिंदी " * 2500 + "\nfrom pathlib import Path\nPath(" + repr(str(marker)) + ").write_text('ok')\n").encode()
        plan, opened = self.writer()
        ident = plan["writer_id"]
        self.assertEqual((opened["state"], opened["next_sequence"], opened["bytes"]), ("OPEN", 0, 0))
        pieces = [source[i:i + transfer.CHUNK_BYTES] for i in range(0, len(source), transfer.CHUNK_BYTES)]
        with transfer.Store(self.project) as store:
            receipt = store.writer_append(ident, 0, transfer.sha256(pieces[0]), pieces[0])
            part = self.writer_path(plan) / "parts/000000.part"
            inode = part.stat().st_ino
            self.assertTrue(store.writer_append(ident, 0, transfer.sha256(pieces[0]), pieces[0])["replayed"])
            self.assertEqual(part.stat().st_ino, inode)
            self.assertEqual(store.writer_status(ident)["next_sequence"], 1)
        with transfer.Store(self.project) as store:
            for sequence in range(1, len(pieces)):
                store.writer_append(ident, sequence, transfer.sha256(pieces[sequence]), pieces[sequence])
            status = store.writer_status(ident)
            self.assertEqual((status["bytes"], status["sha256"]), (len(source), transfer.sha256(source)))
            ready = store.writer_save(ident, len(source), transfer.sha256(source))
            self.assertEqual(ready["state"], "READY")
            self.assertEqual(store.writer_save(ident, len(source), transfer.sha256(source)), ready)
            self.assertEqual(Path(ready["artifact"]).read_bytes(), source)
            self.assertFalse(marker.exists())
            self.error("WRITER_SEALED", store.writer_append, ident, 0, transfer.sha256(pieces[0]), pieces[0])
        argv = transfer.writer_execute_argv("helper.py", self.project, plan, ready)
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(transfer.main(argv[3:]), 0)
        self.assertEqual(marker.read_text(), "ok")

    def test_writer_conflict_gap_empty_limit_and_bad_save_leave_draft_open(self):
        plan, _ = self.writer()
        ident = plan["writer_id"]
        with transfer.Store(self.project) as store:
            self.error("WRITER_INVALID_APPEND", store.writer_append, ident, 0, transfer.sha256(b""), b"")
            self.error("WRITER_OUT_OF_ORDER", store.writer_append, ident, 1, transfer.sha256(b"one\n"), b"one\n")
            store.writer_append(ident, 0, transfer.sha256(b"one\n"), b"one\n")
            before = store.writer_status(ident)
            self.error("TRANSFER_CHUNK_CONFLICT", store.writer_append, ident, 0, transfer.sha256(b"two\n"), b"two\n")
            self.error("TRANSFER_HASH_MISMATCH", store.writer_save, ident, 4, "0" * 64)
            self.error("TRANSFER_HASH_MISMATCH", store.writer_save, ident, 5, transfer.sha256(b"one\n"))
            self.assertEqual(store.writer_status(ident), before)
            self.assertFalse((self.writer_path(plan) / "seal.json").exists())
            self.error("WRITER_INVALID_APPEND", store.writer_append, ident, transfer.MAX_WRITER_PARTS, "0" * 64, b"x")
            self.error("WRITER_INVALID_APPEND", store.writer_append, ident, 1, "0" * 64, b"x" * (transfer.CHUNK_BYTES + 1))
            store.writer_append(ident, 1, transfer.sha256(b"two\n"), b"two\n")

    def test_writer_metadata_conflict_and_corruption_preserve_bytes(self):
        plan, _ = self.writer()
        ident = plan["writer_id"]
        with transfer.Store(self.project) as store:
            other = {**plan["metadata"], "kind": "patch"}
            self.error("TRANSFER_METADATA_CONFLICT", store.writer_begin, ident, other)
            store.writer_append(ident, 0, transfer.sha256(b"data"), b"data")
        part = self.writer_path(plan) / "parts/000000.part"
        bad = part.read_bytes()[:-1] + b"!"
        part.write_bytes(bad)
        with transfer.Store(self.project) as store:
            self.error("TRANSFER_CHUNK_CORRUPT", store.writer_status, ident)
            self.error("TRANSFER_CHUNK_CORRUPT", store.writer_save, ident, 4, transfer.sha256(b"data"))
        self.assertEqual(part.read_bytes(), bad)

    def test_writer_append_interrupted_after_publish_is_one_piece_on_retry(self):
        plan, _ = self.writer()
        ident, data = plan["writer_id"], b"one exact line\n"
        original = transfer._publish
        def lost(directory, name, writer):
            original(directory, name, writer)
            if name.endswith(".part"):
                raise InterruptedError()
        with transfer.Store(self.project) as store, patch.object(transfer, "_publish", side_effect=lost):
            with self.assertRaises(InterruptedError):
                store.writer_append(ident, 0, transfer.sha256(data), data)
        with transfer.Store(self.project) as store:
            self.assertEqual(store.writer_status(ident)["next_sequence"], 1)
            self.assertTrue(store.writer_append(ident, 0, transfer.sha256(data), data)["replayed"])
            self.assertEqual(store.writer_status(ident)["bytes"], len(data))

    def test_writer_interrupted_save_seals_and_resumes_without_overwrite(self):
        plan, _ = self.writer()
        ident, data = plan["writer_id"], b"print('safe')\n"
        original = transfer._publish
        def interrupt(directory, name, writer):
            if name == "complete.json":
                raise InterruptedError()
            return original(directory, name, writer)
        with transfer.Store(self.project) as store:
            store.writer_append(ident, 0, transfer.sha256(data), data)
            with patch.object(transfer, "_publish", side_effect=interrupt), self.assertRaises(InterruptedError):
                store.writer_save(ident, len(data), transfer.sha256(data))
        artifact = self.writer_path(plan) / "payload.py"
        inode = artifact.stat().st_ino
        with transfer.Store(self.project) as store:
            self.assertEqual(store.writer_status(ident)["state"], "SEALED")
            self.error("WRITER_SEALED", store.writer_append, ident, 1, transfer.sha256(b"next"), b"next")
            self.assertEqual(store.writer_save(ident, len(data), transfer.sha256(data))["state"], "READY")
        self.assertEqual(artifact.stat().st_ino, inode)

    def test_writer_saved_pending_job_reconciles_lost_response_without_new_sequence(self):
        plan, opened = self.writer()
        session = transfer.writer_session(plan, opened)
        pending = transfer.writer_append_job(session, "/workspaces/project/helper.py", "/workspaces/project",
                                             b"line one\n", now=1000, job_id="fixed_append")
        saved = json.loads(json.dumps(pending))
        retry = transfer.writer_append_job(saved, "/workspaces/project/helper.py", "/workspaces/project",
                                           b"line one\n", now=9000, job_id="must_not_replace")
        self.assertEqual(retry, saved)
        self.error("WRITER_PENDING_APPEND", transfer.writer_append_job, saved, "/workspaces/project/helper.py",
                   "/workspaces/project", b"line two\n", now=1001)
        self.assertEqual(transfer.writer_acknowledge(saved, opened), saved)
        with transfer.Store(self.project) as store:
            store.writer_append(plan["writer_id"], 0, transfer.sha256(b"line one\n"), b"line one\n")
            status = store.writer_status(plan["writer_id"])
        acknowledged = transfer.writer_acknowledge(saved, status)
        self.assertIsNone(acknowledged["pending"])
        self.assertEqual(acknowledged["next_sequence"], 1)
        next_job = transfer.writer_append_job(acknowledged, "/workspaces/project/helper.py", "/workspaces/project",
                                              b"line two\n", now=1001)
        self.assertEqual(next_job["pending"]["sequence"], 1)
        self.error("WRITER_SESSION_REQUIRES_SAVED_RECEIPT", transfer.writer_session, plan, status)
        wrong = copy.deepcopy(status)
        wrong["last_append"]["sha256"] = "0" * 64
        self.error("WRITER_RECEIPT_MISMATCH", transfer.writer_acknowledge, saved, wrong)

    def test_writer_wrong_destination_and_fresh_run_drift_refused(self):
        plan, _ = self.writer()
        ident, data = plan["writer_id"], b"print('reviewed')\n"
        artifact = self.writer_path(plan) / "payload.py"
        with transfer.Store(self.project) as store:
            store.writer_append(ident, 0, transfer.sha256(data), data)
            artifact.write_bytes(b"unrelated")
            artifact.chmod(0o600)
            self.error("TRANSFER_PAYLOAD_CONFLICT", store.writer_save, ident, len(data), transfer.sha256(data))
            self.assertEqual(artifact.read_bytes(), b"unrelated")
        # A distinct writer proves fresh permissions/hash are checked at RUN.
        plan, _ = self.writer()
        ident = plan["writer_id"]
        with transfer.Store(self.project) as store:
            store.writer_append(ident, 0, transfer.sha256(data), data)
            ready = store.writer_save(ident, len(data), transfer.sha256(data))
            path = Path(ready["artifact"])
            path.chmod(0o660)
            self.error("TRANSFER_UNSAFE_FILE", store.writer_verified_python, ident, transfer.sha256(data))
            path.chmod(0o600)
            path.write_bytes(b"print('changed')\n")
            self.error("TRANSFER_PAYLOAD_CONFLICT", store.writer_verified_python, ident, transfer.sha256(data))

    def test_limits_and_all_generated_argv_fit_current_agent(self):
        data = b"x" * transfer.CHUNK_BYTES
        plan = transfer.plan_bytes(data)
        writer = transfer.writer_plan()
        commands = [transfer.begin_argv("/workspaces/project/helper.py", "/workspaces/project", plan),
                    transfer.chunk_argv("/workspaces/project/helper.py", "/workspaces/project", plan, 0, data),
                    transfer.finalize_argv("/workspaces/project/helper.py", "/workspaces/project", plan),
                    transfer.writer_begin_argv("/workspaces/project/helper.py", "/workspaces/project", writer),
                    transfer.writer_append_argv("/workspaces/project/helper.py", "/workspaces/project", writer, 0, data),
                    transfer.writer_save_argv("/workspaces/project/helper.py", "/workspaces/project", writer, len(data), transfer.sha256(data)),
                    transfer.bootstrap_argv("/workspaces/project", "a" * 40, "b" * 64)]
        import terminal_client
        for argv in commands:
            with self.subTest(operation=argv[5] if len(argv) > 5 else argv):
                self.assertLessEqual(max(map(len, argv)), 4096)
                self.assertLessEqual(sum(map(len, argv)), 16384)
                terminal_client.prepare(argv, cwd="/workspaces/project", now=1000)
        self.assertEqual(len(commands[1][-4:]), 4)
        large = transfer.plan_bytes(b"x" * transfer.MAX_BYTES)
        self.assertEqual(len(large["chunk_sha256"]), 1024)
        self.assertLess(len(transfer.canonical(large["metadata"])), 1024)
        self.error("TRANSFER_SIZE_LIMIT", transfer.plan_bytes, b"x" * (transfer.MAX_BYTES + 1))

    def test_runtime_install_is_private_pinned_and_existing_conflict_unchanged(self):
        source = Path(transfer.__file__).read_bytes()
        digest = transfer.sha256(source)
        first = transfer.install_runtime(self.project, source, digest)
        path = Path(first["helper_path"])
        before = (path.stat().st_ino, path.read_bytes())
        self.assertEqual(transfer.install_runtime(self.project, source, digest), first)
        self.assertEqual((path.stat().st_ino, path.read_bytes()), before)
        self.assertEqual(stat.S_IMODE(path.stat().st_mode), 0o600)
        path.write_bytes(b"unrelated replacement")
        self.error("TRANSFER_METADATA_CONFLICT", transfer.install_runtime, self.project, source, digest)
        self.assertEqual(path.read_bytes(), b"unrelated replacement")
        self.error("TRANSFER_INVALID_RUNTIME", transfer.install_runtime, self.project, source, "0" * 64)

    def test_actual_bootstrap_code_uses_fixed_https_hash_and_never_runs_user_payload(self):
        source = Path(transfer.__file__).read_text().replace('WORKSPACE_ROOT = Path("/workspaces")',
                                                            "WORKSPACE_ROOT = Path(" + repr(str(self.workspace)) + ")").encode()
        digest = transfer.sha256(source)
        class Response(io.BytesIO):
            status = 200
        opened = []
        class Opener:
            def open(self, url, timeout):
                opened.append((url, timeout))
                return Response(source)
        output = io.StringIO()
        with patch("urllib.request.build_opener", return_value=Opener()), \
                patch.object(sys, "argv", ["-c", str(self.project), "a" * 40, digest]), \
                contextlib.redirect_stdout(output):
            exec(transfer.BOOTSTRAP_CODE, {})
        result = json.loads(output.getvalue())
        self.assertEqual(result["state"], "RUNTIME_READY")
        self.assertEqual(Path(result["helper_path"]).read_bytes(), source)
        self.assertEqual(opened, [("https://raw.githubusercontent.com/sundamunda299-rok/Unity-Game-Aris/" + "a" * 40 +
                                  "/Tools/Turbo/terminal_transfer.py", 12)])


if __name__ == "__main__":
    unittest.main()
