#!/usr/bin/env python3
"""Offline journal migration regressions; no logins, dispatches or machines."""
import copy
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import switch_controller as control


REVIEWED_LEGACY = "2ae2d54f4b2de31c41c34ba37e060c69e00f0ab8"
INSTALLED = "e" * 40
UNKNOWN = "d" * 40
PROJECT = "c" * 40
SELECTION = "a" * 32


class RuntimeMigrationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aaris-runtime-migration-", dir="/tmp")
        self.root = Path(self.temporary.name)
        self.phone_home = self.root / "phone-home"
        self.phone_home.mkdir()
        self.home = patch.object(control.Path, "home", return_value=self.phone_home)
        self.home.start()
        self.addCleanup(self.home.stop)
        self.output = io.StringIO()
        self.c = control.Controller(self.root / "config", control.Reporter(self.output))
        self.c.saved_handover = True
        self.c.installed_sha = Mock(return_value=INSTALLED)
        self.execv = patch.object(control.os, "execv", side_effect=AssertionError("No historical re-exec"))
        self.execv_mock = self.execv.start()
        self.addCleanup(self.execv.stop)
        self.forbidden = []
        for name in ("auth", "select_host", "do_codespace_selection", "machines", "stage_credential",
                     "prepare_agent", "remote_transaction", "gh", "gh_json", "request_json"):
            guard = Mock(side_effect=AssertionError("Migration cannot call " + name))
            setattr(self.c, name, guard)
            self.forbidden.append(guard)
        self.selection_file = self.c.selection_path(SELECTION)
        self.profile = self.selection_file.parent / "github-staging"
        control.private_dir(self.profile)
        self.profile_file = self.profile / "hosts.yml"
        self.profile_file.write_text("offline-fixture-existing-profile\n", encoding="utf-8")
        self.selection = {
            "id": SELECTION, "command": control.HOST_SELECTION_COMMAND, "canonical": control.CANONICAL,
            "status": "COMPLETE", "phase": "CODESPACE_ACCOUNT_CONNECTED",
            "machine": "saved-new-codespace", "machine_repository": control.CANONICAL,
            "source_sha": REVIEWED_LEGACY, "hosting_user_id": 7,
            "hosting_login": "saved-owner", "hosting_profile": str(self.profile),
        }
        control.atomic_json(self.selection_file, self.selection)
        self.credential_file = self.selection_file.with_name("credentials.json")
        control.atomic_json(self.credential_file, {"agent_token": "1" * 64, "probe_token": "2" * 64})
        self.c.config["codespace_selected"] = SELECTION
        self.c.config["codespace_selection_operation"] = SELECTION
        self.c.save()
        self.selection_bytes = self.selection_file.read_bytes()
        self.credential_bytes = self.credential_file.read_bytes()
        self.profile_bytes = self.profile_file.read_bytes()

    def tearDown(self):
        self.c.close()
        self.temporary.cleanup()

    def persist_legacy_operation(self, *, source=REVIEWED_LEGACY, inflight=False, **changes):
        operation = {
            "id": SELECTION, "command": "codespace", "canonical": control.CANONICAL,
            "machine": self.selection["machine"], "hosting_login": self.selection["hosting_login"],
            "hosting_user_id": self.selection["hosting_user_id"], "hosting_profile": str(self.profile),
            "codespace_selection_id": SELECTION, "source_sha": source, "project_sha": PROJECT,
            "phase": "START", "status": "PAUSED", "committed": False,
            "last_error": "CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED",
        }
        if inflight:
            operation.update(dispatch_sent=True, remote_prepared=True, commit_requested=True,
                             run_id=123, phase="AGENT_COMMIT_RECONCILE", status="RECONCILE_REQUIRED",
                             credential_staged=True, credential_secret="AARIS_STAGE_" + SELECTION.upper())
        operation.update(changes)
        self.c.op = operation
        self.c.config["operation"] = SELECTION
        self.c.save()
        return copy.deepcopy(operation)

    def assert_preserved(self, before, *, migrated):
        ignored = {"runtime_sha", "cd_runtime_contract"} if migrated else set()
        self.assertEqual({k: v for k, v in self.c.op.items() if k not in ignored},
                         {k: v for k, v in before.items() if k not in ignored})
        self.assertEqual(self.c.op["id"], SELECTION)
        self.assertEqual(self.c.op["machine"], self.selection["machine"])
        self.assertEqual(self.c.op["hosting_profile"], str(self.profile))
        self.assertEqual(self.c.config["operation"], SELECTION)
        self.assertEqual(self.selection_file.read_bytes(), self.selection_bytes)
        self.assertEqual(self.credential_file.read_bytes(), self.credential_bytes)
        self.assertEqual(self.profile_file.read_bytes(), self.profile_bytes)
        self.assertEqual(control.read_json(self.selection_file.with_name("operation.json")), self.c.op)
        if migrated:
            self.assertEqual(self.c.op["runtime_sha"], INSTALLED)
            self.assertIs(type(self.c.op["cd_runtime_contract"]), int)
            self.assertEqual(self.c.op["cd_runtime_contract"], control.CD_RUNTIME_CONTRACT)
        self.execv_mock.assert_not_called()
        for guard in self.forbidden:
            guard.assert_not_called()

    def test_fresh_setup_from_old_selection_uses_current_journal_contract(self):
        # Reproduces load_operation immediately after a superseded candidate
        # has been retired: the saved selection supplies an older source SHA,
        # but the new journal is written by this installed controller.
        self.assertFalse(self.selection_file.with_name("operation.json").exists())
        self.assertIsNone(self.c.saved_controller_blob(REVIEWED_LEGACY))
        self.c.load_operation("codespace", resume=True)
        before = copy.deepcopy(self.c.op)
        self.c.resume_pinned_runtime("codespace", True)
        self.assertEqual(self.c.op["source_sha"], REVIEWED_LEGACY)
        self.assertEqual(self.c.op["codespace_selection_id"], SELECTION)
        self.assert_preserved(before, migrated=True)

    def test_already_blocked_missing_contract_receipt_recovers_in_place(self):
        self.persist_legacy_operation()
        self.c.op = None  # A new invocation reads the already persisted journal.
        self.c.load_operation("codespace", resume=True)
        before = copy.deepcopy(self.c.op)
        self.assertNotIn("cd_runtime_contract", before)
        self.assertIsNone(self.c.saved_controller_blob(REVIEWED_LEGACY))
        self.c.resume_pinned_runtime("codespace", True)
        self.assertEqual(self.c.op["source_sha"], REVIEWED_LEGACY)
        self.assertEqual(self.c.op["project_sha"], PROJECT)
        self.assert_preserved(before, migrated=True)

    def test_reviewed_legacy_inflight_operation_keeps_exact_remote_identity(self):
        before = self.persist_legacy_operation(inflight=True)
        self.c.resume_pinned_runtime("codespace", True)
        self.assert_preserved(before, migrated=True)

    def test_fresh_current_journal_does_not_depend_on_old_cached_source(self):
        selection = dict(self.selection, source_sha=UNKNOWN)
        control.atomic_json(self.selection_file, selection)
        self.selection_bytes = self.selection_file.read_bytes()
        self.c.load_operation("codespace", resume=True)
        before = copy.deepcopy(self.c.op)
        self.assertIsNone(self.c.saved_controller_blob(UNKNOWN))
        self.c.resume_pinned_runtime("codespace", True)
        self.assertEqual(self.c.op["source_sha"], UNKNOWN)
        self.assert_preserved(before, migrated=True)

    def test_unknown_historical_runtime_without_cache_remains_blocked(self):
        for inflight in (False, True):
            with self.subTest(inflight=inflight):
                before = self.persist_legacy_operation(source=UNKNOWN, inflight=inflight)
                self.assertIsNone(self.c.saved_controller_blob(UNKNOWN))
                with self.assertRaisesRegex(control.SetupError, "CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED"):
                    self.c.resume_pinned_runtime("codespace", True)
                self.assert_preserved(before, migrated=False)

    def test_unknown_cached_controller_cannot_authorize_historical_migration(self):
        release = self.phone_home / ".local/share/aaris-termux/repos/1476186335/releases" / UNKNOWN
        script = release / "Tools/Codespaces/switch_controller.py"
        script.parent.mkdir(parents=True)
        script.write_text("# An unreviewed historical controller.\n", encoding="utf-8")
        (release / "SOURCE_SHA").write_text(UNKNOWN + "\n", encoding="utf-8")
        before = self.persist_legacy_operation(source=UNKNOWN, inflight=True)
        self.assertNotIn(self.c.saved_controller_blob(UNKNOWN), control.CD_COMPATIBLE_CONTROLLER_BLOBS)
        with self.assertRaisesRegex(control.SetupError, "CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED"):
            self.c.resume_pinned_runtime("codespace", True)
        self.assert_preserved(before, migrated=False)

    def test_explicit_incompatible_contract_is_not_overridden_by_known_source_or_blob(self):
        reviewed_blob = next(iter(control.CD_COMPATIBLE_CONTROLLER_BLOBS))
        for source in (REVIEWED_LEGACY, INSTALLED, UNKNOWN, None):
            for contract in (None, False, True, 0, 2, "1"):
                with self.subTest(source=source, contract=contract):
                    before = self.persist_legacy_operation(source=source, inflight=True,
                                                          cd_runtime_contract=contract)
                    if source is None:
                        self.c.op.pop("source_sha")
                        self.c.save()
                        before = copy.deepcopy(self.c.op)
                    with patch.object(self.c, "saved_controller_blob", return_value=reviewed_blob):
                        with self.assertRaises(control.SetupError):
                            self.c.resume_pinned_runtime("codespace", True)
                    self.assert_preserved(before, migrated=False)


if __name__ == "__main__":
    unittest.main()
