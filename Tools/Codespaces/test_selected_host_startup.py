#!/usr/bin/env python3
"""Offline selected-host startup, immutable dispatch and safe retry regressions."""
import base64
import copy
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import switch_controller as control


SELECTION = "a" * 32
ORIGINAL = "b" * 40
INSTALLED = "c" * 40
PROJECT = "d" * 40
BROKER = "https://aaris-turbo-unity-game-aris.selected-account.workers.dev"


class SelectedHostStartupTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aaris-selected-startup-", dir="/tmp")
        self.base = Path(self.temporary.name)
        self.output = io.StringIO()
        self.c = control.Controller(self.base / "config", control.Reporter(self.output))
        self.c.saved_handover = True
        self.c.installed_sha = Mock(return_value=INSTALLED)
        self.c.auth = Mock(side_effect=AssertionError("No new login"))
        self.c.machines = Mock(side_effect=AssertionError("No machine selection or creation"))
        self.c.do_codespace_selection = Mock(side_effect=AssertionError("No new host"))
        self.selection_path = self.c.selection_path(SELECTION)
        self.profile = self.selection_path.parent / "github-staging"
        control.private_dir(self.profile)
        self.profile_path = self.profile / "hosts.yml"
        self.profile_path.write_text("fixture-existing-authorized-profile\n", encoding="utf-8")
        self.profile_bytes = self.profile_path.read_bytes()
        self.selection = {
            "id": SELECTION, "command": control.HOST_SELECTION_COMMAND, "canonical": control.CANONICAL,
            "status": "COMPLETE", "phase": "CODESPACE_ACCOUNT_CONNECTED", "machine": "saved-new-machine",
            "machine_id": 71, "machine_repository": control.CANONICAL, "machine_state": "Shutdown",
            "source_sha": ORIGINAL, "hosting_login": "saved-owner", "hosting_user_id": 7,
            "hosting_profile": str(self.profile), "created_codespace": True,
            "create_display_name": "aaris-setup-" + SELECTION[:16],
        }
        control.atomic_json(self.selection_path, self.selection)
        self.c.config.update(codespace_selected=SELECTION, codespace_selection_operation=SELECTION)
        self.c.save()
        self.c.load_operation("codespace", resume=True)
        self.c.op.update(project_sha=PROJECT, broker_url=BROKER)
        self.c.credentials()
        self.c.save()
        self.staged = []
        self.dispatched = []
        self.logs = ""
        self.c.gh = Mock(side_effect=self.github_command)
        self.c.gh_json = Mock(side_effect=AssertionError("Unexpected GitHub read"))
        self.c.remote_transaction = Mock(return_value={"state": "PREPARED"})
        self.no_sleep = patch.object(control.time, "sleep")
        self.no_sleep.start()

    def tearDown(self):
        self.no_sleep.stop()
        self.c.close()
        self.temporary.cleanup()

    def github_command(self, args, profile=None, **kwargs):
        if args[:2] == ["auth", "token"]:
            self.assertEqual(profile, str(self.profile))
            return 0, "fixture_saved_host_token_1234567890\n"
        if args[:2] == ["secret", "set"]:
            self.assertEqual(control.read_json(self.c.secrets_file().with_name("operation.json"))["bootstrap_source_sha"],
                             self.c.op["bootstrap_source_sha"])
            self.staged.append(json.loads(kwargs["data"]))
            return 0, ""
        if args[:2] == ["workflow", "run"]:
            self.assertTrue(control.read_json(self.c.secrets_file().with_name("operation.json"))["dispatch_sent"])
            self.dispatched.append(list(args))
            return 0, ""
        if args[:2] == ["run", "view"] and "--log" in args:
            return 0, self.logs
        if args[:2] == ["secret", "delete"]:
            return 0, ""
        raise AssertionError("Unexpected GitHub operation: " + repr(args[:2]))

    def successful_run(self):
        self.c.find_run = Mock(side_effect=[None, {"databaseId": 456, "status": "completed", "conclusion": "success"}])

    def failure_receipt(self, *, source=None, unknown=False):
        return {
            "version": 1, "canonical": control.CANONICAL, "repository_id": control.REPOSITORY_ID,
            "actor_id": control.OWNER_ID, "transaction_id": self.c.op["id"],
            "source_sha": source or self.c.op.get("bootstrap_source_sha", self.c.op["source_sha"]),
            "hosting_login": self.c.op["hosting_login"], "machine": self.c.op["machine"],
            "agent_prepare_sent": False, "create_outcome": "NOT_REQUESTED",
            "start_outcome": "UNKNOWN" if unknown else "NOT_REQUESTED", "retry_safe": not unknown,
            "error": "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED", "http_status": 0,
        }

    def failed_run(self, receipt, *, reason="MISSING_SELECTION_PROVENANCE"):
        encoded = base64.urlsafe_b64encode(json.dumps(receipt).encode()).decode().rstrip("=")
        self.logs = ("runner TURBO_PRE_AGENT_FAILURE=" + encoded + "\n"
                     "runner TURBO_STARTUP_REVIEW_REASON=" + reason + "\n"
                     "runner TURBO_EXISTING_STARTUP_REVIEW_REQUIRED\n")
        self.c.find_run = Mock(return_value={"databaseId": 123, "status": "completed", "conclusion": "failure"})
        self.c.gh_json = Mock(return_value={
            "id": 123, "event": "workflow_dispatch", "head_branch": control.BRANCH,
            "path": ".github/workflows/aaris-turbo-bootstrap.yml", "repository": {"id": control.REPOSITORY_ID},
            "actor": {"id": control.OWNER_ID},
        })
        self.c.op.update(dispatch_sent=True, credential_staged=True,
                         credential_secret="AARIS_STAGE_" + self.c.op["id"].upper())
        self.c.save()

    def assert_saved_identity(self):
        self.assertEqual(self.c.op["source_sha"], ORIGINAL)
        self.assertEqual(self.c.op["project_sha"], PROJECT)
        self.assertEqual(self.c.op["machine"], self.selection["machine"])
        self.assertEqual(self.c.op["hosting_profile"], str(self.profile))
        self.assertEqual(self.profile_path.read_bytes(), self.profile_bytes)
        self.assertEqual(control.read_json(self.selection_path), self.selection)
        self.c.auth.assert_not_called()
        self.c.machines.assert_not_called()
        self.c.do_codespace_selection.assert_not_called()

    def test_old_selection_uses_current_bootstrap_with_original_creation_evidence(self):
        original_credentials = self.c.secrets_file().read_bytes()
        self.successful_run()
        self.assertTrue(self.c.prepare_agent(BROKER))
        self.assertEqual(self.c.op["bootstrap_source_sha"], INSTALLED)
        self.assertEqual(len(self.dispatched), 1)
        self.assertIn("source_sha=" + INSTALLED, self.dispatched[0])
        self.assertNotIn("source_sha=" + ORIGINAL, self.dispatched[0])
        self.assertEqual(self.staged[0]["selected_host"], {
            "version": 1, "selection_id": SELECTION, "machine": self.selection["machine"], "machine_id": 71,
            "repository": control.CANONICAL, "hosting_login": "saved-owner", "hosting_user_id": 7,
            "source_sha": ORIGINAL, "created_codespace": True,
            "create_display_name": "aaris-setup-" + SELECTION[:16],
        })
        self.assertNotIn("hosting_profile", self.staged[0]["selected_host"])
        self.assertEqual(self.c.secrets_file().read_bytes(), original_credentials)
        self.assert_saved_identity()

    def test_exact_legacy_cancelled_failure_retries_new_id_without_repinning_project(self):
        receipt = self.failure_receipt()
        self.failed_run(receipt)
        with self.assertRaisesRegex(control.SetupError, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["status"], "CANCELLED")
        failed_path = self.c.secrets_file().with_name("operation.json")
        failed_bytes = failed_path.read_bytes()
        self.assertFalse(self.c.secrets_file().exists())
        self.c.load_operation("codespace", resume=True)
        self.assertNotEqual(self.c.op["id"], SELECTION)
        self.assertEqual(self.c.op["bootstrap_retry"], {
            "operation_id": SELECTION, "run_id": 123, "source_sha": ORIGINAL,
            "error": "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED",
        })
        self.assertNotIn("dispatch_sent", self.c.op)
        self.assertNotIn("bootstrap_source_sha", self.c.op)
        self.successful_run()
        self.logs = ""
        self.assertTrue(self.c.prepare_agent(BROKER))
        self.assertEqual(len(self.dispatched), 1)
        self.assertIn("transaction_id=" + self.c.op["id"], self.dispatched[0])
        self.assertIn("source_sha=" + INSTALLED, self.dispatched[0])
        self.assertEqual(self.staged[0]["selected_host"]["selection_id"], SELECTION)
        self.assertEqual(failed_path.read_bytes(), failed_bytes)
        self.assert_saved_identity()

    def test_legacy_inflight_dispatch_keeps_original_runtime_and_secret(self):
        self.c.op.update(dispatch_sent=True, credential_staged=True)
        self.c.find_run = Mock(return_value=None)
        self.c.gh = Mock(side_effect=AssertionError("No duplicate dispatch or secret rewrite"))
        with self.assertRaisesRegex(control.SetupError, "WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED"):
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["bootstrap_source_sha"], ORIGINAL)
        self.c.installed_sha.assert_not_called()
        self.c.gh.assert_not_called()
        self.assert_saved_identity()

    def test_lost_new_dispatch_keeps_runtime_pin_after_phone_update(self):
        self.c.find_run = Mock(return_value=None)
        with self.assertRaisesRegex(control.SetupError, "WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED"):
            self.c.prepare_agent(BROKER)
        first_secret = copy.deepcopy(self.staged[0])
        self.c.installed_sha.return_value = "e" * 40
        with self.assertRaisesRegex(control.SetupError, "WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED"):
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["bootstrap_source_sha"], INSTALLED)
        self.assertEqual(len(self.dispatched), 1)
        self.assertEqual(self.staged, [first_secret])
        self.assert_saved_identity()

    def test_existing_run_receipt_prevents_secret_write_or_dispatch_without_legacy_flags(self):
        self.c.op.update(run_id=123, credential_staged=False)
        self.c.find_run = Mock(return_value=None)
        self.c.gh = Mock(side_effect=AssertionError("Existing run is read-only reconciliation"))
        with self.assertRaisesRegex(control.SetupError, "WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED"):
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["bootstrap_source_sha"], ORIGINAL)
        self.c.gh.assert_not_called()
        self.assertEqual(self.c.op["run_id"], 123)

    def test_run_only_cancel_preserves_credentials_until_exact_remote_abort_is_confirmed(self):
        self.c.op.update(run_id=123, credential_staged=True,
                         credential_secret="AARIS_STAGE_" + SELECTION.upper())
        before = self.c.secrets_file().read_bytes()
        self.c.gh = Mock(return_value=(0, ""))
        self.c.remote_transaction = Mock(side_effect=control.SetupError("REMOTE_TRANSACTION_OUTCOME_UNCONFIRMED"))
        self.c.cancel()
        self.assertEqual(self.c.op["status"], "CANCEL_PENDING_RECONCILIATION")
        self.c.remote_transaction.assert_called_once_with("abort")
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.assertTrue(self.c.op["credential_staged"])
        self.assertFalse(any(call.args[0][:2] == ["secret", "delete"] for call in self.c.gh.call_args_list))
        self.assert_saved_identity()

    def test_run_only_missing_broker_is_reconciliation_not_prerequisite_cancellation(self):
        self.c.op.pop("broker_url")
        self.c.op["run_id"] = 123
        self.c.ensure_master = Mock(return_value=False)
        before = self.c.secrets_file().read_bytes()
        with self.assertRaisesRegex(control.SetupError, "SAVED_BROKER_IDENTITY_MISSING_RECONCILE_REQUIRED"):
            self.c.do_codespace()
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.assertEqual(self.c.op["run_id"], 123)
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.c.gh.assert_not_called()
        self.c.remote_transaction.assert_not_called()

    def test_legacy_prerequisite_cancellation_cannot_overwrite_a_saved_run(self):
        self.c.op.update(run_id=123, status="CANCELLED", phase="CLOUDFLARE_REQUIRED")
        self.c.save()
        path = self.c.secrets_file().with_name("operation.json")
        before = path.read_bytes()
        with self.assertRaisesRegex(control.SetupError, "SAVED_BROKER_IDENTITY_MISSING_RECONCILE_REQUIRED"):
            self.c.load_operation("codespace", resume=True)
        self.assertEqual(path.read_bytes(), before)
        self.assertEqual(self.c.config["operation"], SELECTION)
        self.c.gh.assert_not_called()

    def test_empty_or_malformed_remote_receipt_is_never_evidence_of_a_fresh_attempt(self):
        self.assertFalse(control.Controller.agent_request_recorded({"committed": False}))
        for key in ("run_id", "dispatch_sent", "remote_prepared", "commit_requested", "agent_ready"):
            for value in (None, [], {}, "", 0):
                with self.subTest(key=key, value=value):
                    self.assertTrue(control.Controller.agent_request_recorded({key: value}))

    def test_old_staged_secret_is_refreshed_before_dispatch_with_same_agent_credential(self):
        token = self.c.credentials()["agent_token"]
        self.c.op.update(credential_staged=True, credential_secret="AARIS_STAGE_" + SELECTION.upper())
        self.c.stage_credential()
        self.assertEqual(len(self.staged), 1)
        self.assertEqual(self.staged[0]["agent_token"], token)
        self.assertIn("selected_host", self.staged[0])
        self.assertEqual(self.c.op["credential_bootstrap_source_sha"], INSTALLED)
        self.c.stage_credential()
        self.assertEqual(len(self.staged), 1)
        self.assertFalse(self.dispatched)
        self.assert_saved_identity()

    def test_lost_stage_acknowledgement_reuses_same_secret_body_before_any_dispatch(self):
        original = self.c.gh.side_effect
        def lost_once(args, profile=None, **kwargs):
            result = original(args, profile, **kwargs)
            if args[:2] == ["secret", "set"] and len(self.staged) == 1:
                raise control.SetupError("TRANSPORT_OUTCOME_UNCONFIRMED")
            return result
        self.c.gh.side_effect = lost_once
        with self.assertRaisesRegex(control.SetupError, "TRANSPORT_OUTCOME_UNCONFIRMED"):
            self.c.stage_credential()
        self.assertNotIn("credential_bootstrap_source_sha", self.c.op)
        self.c.stage_credential()
        self.assertEqual(len(self.staged), 2)
        self.assertEqual(self.staged[0], self.staged[1])
        self.assertFalse(self.dispatched)
        self.assert_saved_identity()

    def test_missing_creation_proof_is_not_replaced_with_current_transaction_identity(self):
        for changes in ({"created_codespace": False}, {"created_codespace": 1}, {"machine_id": True},
                        {"create_display_name": "aaris-setup-" + "f" * 16}, {"machine_repository": "other/repo"}):
            with self.subTest(changes=changes):
                control.atomic_json(self.selection_path, {**self.selection, **changes})
                self.assertIsNone(self.c.selected_host_startup_evidence())
        self.c.gh.assert_not_called()

    def test_reselection_stages_new_login_and_original_machine_creation_together(self):
        current_id = "e" * 32
        current_path = self.c.selection_path(current_id)
        current_profile = current_path.parent / "github-staging"
        current = {**self.selection, "id": current_id, "hosting_profile": str(current_profile),
                   "created_codespace": False, "source_sha": INSTALLED}
        current.pop("create_display_name")
        control.atomic_json(current_path, current)
        self.c.op.update(codespace_selection_id=current_id, hosting_profile=str(current_profile))
        self.profile = current_profile  # The GitHub mock rejects any other token source.
        self.c.stage_credential()
        evidence = self.staged[0]["selected_host"]
        self.assertEqual((evidence["selection_id"], evidence["source_sha"]), (SELECTION, ORIGINAL))
        self.assertEqual(control.read_json(current_path), current)
        for changes in ({"machine_id": 72}, {"machine": "another-host"}, {"hosting_user_id": 8},
                        {"hosting_login": "other-user"}, {"created_codespace": False}):
            with self.subTest(changes=changes):
                control.atomic_json(self.selection_path, {**self.selection, **changes})
                self.assertIsNone(self.c.selected_host_startup_evidence())

    def test_changed_selection_identity_refuses_before_staging_credential(self):
        for changes in ({"machine": "other-machine"}, {"hosting_login": "other-owner"},
                        {"hosting_user_id": 8}, {"hosting_profile": str(self.base / "other-profile")}):
            with self.subTest(changes=changes):
                control.atomic_json(self.selection_path, {**self.selection, **changes})
                with self.assertRaisesRegex(control.SetupError, "CODESPACE_SELECTION_RECEIPT_INVALID"):
                    self.c.stage_credential()
        self.c.gh.assert_not_called()

    def test_failure_receipt_uses_frozen_bootstrap_source_and_keeps_reason(self):
        self.c.bootstrap_runtime()
        self.failed_run(self.failure_receipt(), reason="STARTUP_CONTENT_CHANGED")
        with self.assertRaises(control.SetupError) as caught:
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.op["pre_agent_failure"]["source_sha"], INSTALLED)
        self.assertEqual(self.c.op["startup_review_reason"], "STARTUP_CONTENT_CHANGED")
        self.c.reporter.error(caught.exception)
        self.assertIn("startup_review=STARTUP_CONTENT_CHANGED", self.output.getvalue())
        self.assertNotIn("नया account", self.output.getvalue())
        self.assert_saved_identity()

    def test_persisted_old_cancelled_receipt_without_bootstrap_field_recovers_directly(self):
        self.c.op.update(status="CANCELLED", dispatch_sent=True, run_id=123,
                         pre_agent_failure=self.failure_receipt(), pre_agent_failure_safe=True)
        self.c.save()
        path = self.c.secrets_file().with_name("operation.json")
        old_bytes = path.read_bytes()
        self.c.op = None
        self.c.load_operation("codespace", resume=True)
        self.assertNotEqual(self.c.op["id"], SELECTION)
        self.assertEqual(self.c.bootstrap_runtime(), INSTALLED)
        self.assertEqual(self.c.op["bootstrap_retry"]["source_sha"], ORIGINAL)
        self.assertEqual(path.read_bytes(), old_bytes)
        self.assert_saved_identity()

    def test_original_source_failure_receipt_cannot_retire_new_bootstrap_attempt(self):
        self.c.bootstrap_runtime()
        self.failed_run(self.failure_receipt(source=ORIGINAL))
        before = self.c.secrets_file().read_bytes()
        with self.assertRaises(control.SetupError):
            self.c.prepare_agent(BROKER)
        self.assertNotIn("pre_agent_failure_safe", self.c.op)
        self.assertNotEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.c.gh_json.assert_not_called()

    def test_failed_local_verification_after_confirmed_start_preserves_selection_and_receipt(self):
        self.c.bootstrap_runtime()
        receipt = {**self.failure_receipt(), "start_outcome": "CONFIRMED"}
        self.failed_run(receipt, reason="LOCAL_CHECKOUT_UNCONFIRMED")
        with self.assertRaises(control.SetupError) as caught:
            self.c.prepare_agent(BROKER)
        self.c.reporter.error(caught.exception)
        self.assertIn("startup_review=LOCAL_CHECKOUT_UNCONFIRMED", self.output.getvalue())
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.op["pre_agent_failure"], receipt)
        self.assertIs(self.c.op["pre_agent_failure_safe"], True)
        previous_id = self.c.op["id"]
        previous_path = self.c.secrets_file().with_name("operation.json")
        previous_bytes = previous_path.read_bytes()
        self.c.op = None
        self.c.load_operation("codespace", resume=True)
        self.assertNotEqual(self.c.op["id"], previous_id)
        self.assertEqual(self.c.op["bootstrap_retry"]["operation_id"], previous_id)
        self.assertEqual(self.c.selected_host_startup_evidence()["selection_id"], SELECTION)
        self.assertEqual(previous_path.read_bytes(), previous_bytes)
        self.assert_saved_identity()
        self.assertFalse(self.dispatched)

    def test_local_startup_failure_reason_is_allowed_without_raw_remote_output(self):
        logs = "TURBO_STARTUP_REVIEW_REASON=LOCAL_STARTUP_CONTENT_CHANGED\nTURBO_EXISTING_STARTUP_REVIEW_REQUIRED\n"
        failure = self.c.workflow_failure(logs)
        self.assertEqual(failure.startup_reason, "LOCAL_STARTUP_CONTENT_CHANGED")
        self.c.reporter.error(failure)
        self.assertIn("startup_review=LOCAL_STARTUP_CONTENT_CHANGED", self.output.getvalue())

    def test_unknown_start_receipt_retains_same_operation_and_never_retries(self):
        self.failed_run(self.failure_receipt(unknown=True))
        before = self.c.secrets_file().read_bytes()
        with self.assertRaises(control.SetupError):
            self.c.prepare_agent(BROKER)
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.c.load_operation("codespace", resume=True)
        self.assertEqual(self.c.op["id"], SELECTION)
        self.assertEqual(self.c.op["bootstrap_source_sha"], ORIGINAL)
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.assertFalse(self.dispatched)

    def test_cancelled_label_cannot_overrule_an_unknown_start_receipt(self):
        self.c.op.update(status="CANCELLED", dispatch_sent=True, run_id=123,
                         pre_agent_failure=self.failure_receipt(unknown=True), pre_agent_failure_safe=False)
        self.c.save()
        before = self.c.secrets_file().read_bytes()
        with self.assertRaisesRegex(control.SetupError, "PRE_AGENT_FAILURE_RECONCILIATION_REQUIRED"):
            self.c.load_operation("codespace", resume=True)
        self.assertEqual(self.c.config["operation"], SELECTION)
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.c.gh.assert_not_called()

    def test_unknown_or_duplicate_startup_reasons_never_enter_diagnostics(self):
        for marker in ("PRIVATE_TOKEN_123", "STARTUP_CONTENT_CHANGED\nTURBO_STARTUP_REVIEW_REASON=GIT_REF_UNREVIEWED"):
            with self.subTest(marker=marker):
                logs = "TURBO_STARTUP_REVIEW_REASON=" + marker + "\nTURBO_EXISTING_STARTUP_REVIEW_REQUIRED\n"
                failure = self.c.workflow_failure(logs)
                self.assertIsNone(failure.startup_reason)
                self.c.reporter.error(failure)
        self.assertNotIn("startup_review=", self.output.getvalue())
        self.assertNotIn("PRIVATE_TOKEN_123", self.output.getvalue())

    def test_invalid_bootstrap_pin_refuses_without_staging_or_dispatch(self):
        self.c.op["bootstrap_source_sha"] = True
        with self.assertRaisesRegex(control.SetupError, "OPERATION_BOOTSTRAP_SOURCE_SHA_INVALID"):
            self.c.prepare_agent(BROKER)
        self.c.gh.assert_not_called()


if __name__ == "__main__":
    unittest.main()
