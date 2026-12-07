#!/usr/bin/env python3
"""Authenticated same-machine renewal without login, VM creation or old-job replay."""
import copy
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import switch_controller as control


NOW = 1_800_000_000
OLD_ID = "a" * 32
NEW_ID = "b" * 32
OLD_SOURCE = "c" * 40
NEW_SOURCE = "d" * 40
BROKER = "https://aaris-turbo-unity-game-aris.saved-account.workers.dev"


class TerminalSessionRenewalTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aaris-terminal-renewal-", dir="/tmp")
        self.base = Path(self.temporary.name)
        self.c = control.Controller(self.base, control.Reporter(io.StringIO()))
        self.c.terminal_only = True
        self.c.op = {
            "id": OLD_ID, "command": "codespace", "canonical": control.CANONICAL,
            "source_sha": OLD_SOURCE, "status": "PROVISIONING", "committed": True,
            "agent_ready": True, "machine": "saved-machine", "broker_url": BROKER,
            "hosting_login": "saved-owner", "hosting_user_id": 23,
            "hosting_profile": str(self.base / "saved-host"),
            "project_target": control.DEFAULT_MAIN.receipt(),
            "project_sha": "e" * 40, "provision_installed": True,
            "terminal_probe_pending": {"id": "terminal_probe_" + "f" * 32, "requested_at": NOW - 900},
        }
        self.c.config.update(operation=OLD_ID, project_operation=OLD_ID,
                             active={"machine": "saved-machine", "broker_url": BROKER, "operation": OLD_ID})
        self.c.credentials()
        self.c.save()
        self.old_path = self.base / "operations" / OLD_ID / "operation.json"
        self.old_bytes = self.old_path.read_bytes()
        self.credential_path = self.old_path.with_name("credentials.json")
        self.credential_bytes = self.credential_path.read_bytes()
        self.saved_config = copy.deepcopy(self.c.config)
        self.c.github_user = Mock(return_value={"id": 23, "login": "saved-owner"})
        self.c.installed_sha = Mock(return_value=NEW_SOURCE)
        self.c.auth = Mock(side_effect=AssertionError("No interactive authorization"))
        self.c.gh = Mock(side_effect=AssertionError("No create/start/SSH or GitHub write during renewal preparation"))
        self.status = {
            "ok": True, "transaction_id": OLD_ID, "machine": "saved-machine",
            "state": "ready", "selected": True, "generation": 2, "active_generation": 2,
            "last_seen": NOW - 10, "expires_at": NOW + 600, "retired": False,
        }
        self.c.request_json = Mock(side_effect=lambda *args, **kwargs: copy.deepcopy(self.status))
        self.clock = patch.object(control.time, "time", return_value=NOW)
        self.clock.start()
        self.ident = patch.object(control.secrets, "token_hex", return_value=NEW_ID)
        self.ident.start()

    def tearDown(self):
        self.ident.stop()
        self.clock.stop()
        self.c.close()
        self.temporary.cleanup()

    def assert_old_preserved(self):
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)
        self.assertEqual(self.credential_path.read_bytes(), self.credential_bytes)
        self.assertEqual(self.c.config["project_operation"], OLD_ID)
        self.assertEqual(self.c.config["active"], self.saved_config["active"])
        self.c.auth.assert_not_called()
        self.c.gh.assert_not_called()

    def test_fresh_selected_session_is_reused_without_host_login_or_new_operation(self):
        self.assertFalse(self.c.renew_terminal_if_needed())
        self.c.github_user.assert_not_called()
        self.c.installed_sha.assert_not_called()
        self.assertEqual(self.c.config, self.saved_config)
        self.assert_old_preserved()

    def test_expired_session_creates_one_current_source_same_host_renewal(self):
        self.status["expires_at"] = NOW - 1
        self.assertTrue(self.c.renew_terminal_if_needed())
        self.assertEqual(self.c.op["id"], NEW_ID)
        self.assertEqual(self.c.op["renewal_of"], OLD_ID)
        self.assertEqual(self.c.op["renewal_generation"], 2)
        self.assertEqual(self.c.op["renewal_reason"], "SESSION_EXPIRED")
        self.assertEqual(self.c.op["source_sha"], NEW_SOURCE)
        self.assertEqual(self.c.op["machine"], "saved-machine")
        self.assertEqual(self.c.op["hosting_user_id"], 23)
        self.assertEqual(self.c.op["project_target"], control.DEFAULT_MAIN.receipt())
        self.assertFalse(self.c.op["committed"])
        self.assertNotIn("agent_ready", self.c.op)
        self.assertNotIn("terminal_probe_pending", self.c.op)
        self.assertNotIn("project_sha", self.c.op)
        self.assertFalse(self.c.secrets_file().exists())
        self.assertEqual(control.read_json(self.c.config_file)["operation"], NEW_ID)
        self.assertEqual(control.read_json(self.c.secrets_file().with_name("operation.json")), self.c.op)
        self.assert_old_preserved()

    def test_stale_session_preserves_uncertain_jobs_for_normal_handover_drain(self):
        self.status.update(last_seen=NOW - 91, running_jobs=1, expired_running_jobs=1)
        self.assertTrue(self.c.renew_terminal_if_needed())
        self.assertEqual(self.c.op["renewal_reason"], "AGENT_STALE")
        self.assertEqual(json.loads(self.old_bytes)["terminal_probe_pending"],
                         control.read_json(self.old_path)["terminal_probe_pending"])
        self.assert_old_preserved()

    def test_interrupted_uncommitted_renewal_never_creates_another_generation(self):
        self.status["expires_at"] = NOW - 1
        self.assertTrue(self.c.renew_terminal_if_needed())
        before = copy.deepcopy(self.c.op)
        self.c.request_json.reset_mock()
        self.c.github_user.reset_mock()
        self.assertFalse(self.c.renew_terminal_if_needed())
        self.assertEqual(self.c.op, before)
        self.c.request_json.assert_not_called()
        self.c.github_user.assert_not_called()
        self.assert_old_preserved()

    def test_mode_guard_does_not_change_normal_project_setup(self):
        self.c.terminal_only = False
        self.status["expires_at"] = NOW - 1
        self.assertFalse(self.c.renew_terminal_if_needed())
        self.c.request_json.assert_not_called()
        self.assert_old_preserved()

    def test_generation_or_selection_mismatch_refuses_without_new_journal(self):
        self.status["expires_at"] = NOW - 1
        for changes in ({"selected": False}, {"active_generation": 3}, {"retired": True},
                        {"state": "committed"}, {"detach_pending": True}):
            with self.subTest(changes=changes):
                original = copy.deepcopy(self.status)
                self.status.update(changes)
                with self.assertRaisesRegex(control.SetupError, "TERMINAL_SAVED_GENERATION_RECONCILE_REQUIRED"):
                    self.c.renew_terminal_if_needed()
                self.status = original
                self.assertEqual(self.c.config, self.saved_config)
                self.assertFalse((self.base / "operations" / NEW_ID).exists())
        self.assert_old_preserved()

    def test_revoked_grant_is_not_replaced_or_reauthorized(self):
        self.c.request_json.side_effect = control.SetupError("BROKER_HTTP_FAILED", http=401)
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_SAVED_GRANT_REVOKED_RECONCILE_REQUIRED"):
            self.c.renew_terminal_if_needed()
        self.c.github_user.assert_not_called()
        self.assertEqual(self.c.config, self.saved_config)
        self.assert_old_preserved()

    def test_missing_or_changed_host_authorization_never_opens_login(self):
        self.status["last_seen"] = NOW - 100
        for user, code in (({}, "SAVED_HOST_AUTHORIZATION_REQUIRED_NO_LOGIN"),
                           ({"id": 24, "login": "saved-owner"}, "CODESPACE_HOST_ACCOUNT_CHANGED")):
            with self.subTest(code=code):
                self.c.github_user.return_value = user
                with self.assertRaisesRegex(control.SetupError, code):
                    self.c.renew_terminal_if_needed()
                self.assertEqual(self.c.config, self.saved_config)
        self.assert_old_preserved()

    def test_malformed_or_future_timestamps_are_not_stale_evidence(self):
        for changes in ({"last_seen": None}, {"last_seen": NOW + 61},
                        {"expires_at": "expired"}, {"last_seen": 0}):
            with self.subTest(changes=changes):
                original = copy.deepcopy(self.status)
                self.status.update(changes)
                with self.assertRaisesRegex(control.SetupError, "TERMINAL_SESSION_TIMESTAMPS_UNCONFIRMED"):
                    self.c.renew_terminal_if_needed()
                self.status = original
        self.c.github_user.assert_not_called()
        self.assert_old_preserved()

    def test_current_different_selection_is_not_overridden(self):
        self.c.read_codespace_selection = Mock(return_value={"machine": "another-machine", "hosting_login": "another-owner"})
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_SAVED_SELECTION_CHANGED"):
            self.c.renew_terminal_if_needed()
        self.c.request_json.assert_not_called()
        self.assertEqual(self.c.config, self.saved_config)
        self.assert_old_preserved()

    def test_fresh_agent_renews_with_newly_selected_login(self):
        profile = str(self.base / "newer-saved-host")
        self.c.read_codespace_selection = Mock(return_value={"id": "f" * 32, "machine": "saved-machine",
            "hosting_login": "saved-owner", "hosting_user_id": 23, "hosting_profile": profile})
        self.assertTrue(self.c.renew_terminal_if_needed())
        self.c.github_user.assert_called_once_with(profile)
        self.assertEqual(self.c.op["hosting_profile"], profile)
        self.assertEqual(self.c.op["codespace_selection_id"], "f" * 32)
        self.assertEqual(self.c.op["renewal_reason"], "HOST_LOGIN_CHANGED")
        self.assert_old_preserved()


class SavedHandoverContinuationTests(unittest.TestCase):
    def setUp(self):
        TerminalSessionRenewalTests.setUp(self)
        self.c.terminal_only = False
        self.c.saved_handover = True
        self.c.op.update(project_dir="/workspaces/Unity-Game-Aris", git_bridge_ready=True,
                         provision_runtime_sha=OLD_SOURCE)
        self.c.save()
        self.project = copy.deepcopy(self.c.op)
        self.old_bytes = self.old_path.read_bytes()
        self.active = copy.deepcopy(self.project)
        for key in ("project_sha", "project_dir", "git_bridge_ready", "provision_installed",
                    "provision_runtime_sha", "terminal_probe_pending"):
            self.active.pop(key, None)
        self.active.update(id=NEW_ID, source_sha=NEW_SOURCE, status="TERMINAL_READY", renewal_of=OLD_ID)
        self.active_path = self.base / "operations" / NEW_ID / "operation.json"
        control.atomic_json(self.active_path, self.active)
        control.atomic_json(self.active_path.with_name("credentials.json"), json.loads(self.credential_bytes))
        self.c.config["active"] = {key: self.active[key] for key in (
            "machine", "broker_url", "hosting_login", "hosting_profile")}
        self.c.config["active"]["operation"] = NEW_ID
        self.c.config["desired_broker"] = {"broker_url": BROKER, "state": "CONNECTED"}
        self.c.save()
        self.status.update(transaction_id=NEW_ID, generation=3, active_generation=3)
        self.events = []
        self.c.ensure_master = Mock(return_value=True)
        self.c.ensure_terminal_broker = Mock(side_effect=lambda broker: self.events.append(("broker", self.c.op["id"])))
        self.c.retry_cleanup = Mock()
        self.c.verify_terminal_command = Mock(side_effect=lambda: self.events.append(("probe", self.c.op["id"])))
        self.c.restore_handoff = Mock()
        def discover():
            self.events.append(("project", self.c.op["id"]))
            self.c.container = {"kind": "ubuntu"}
            self.c.supervisor_present = True
        self.c.discover_project = Mock(side_effect=discover)
        self.c.provision_watch = Mock(side_effect=lambda: self.events.append(("provision", self.c.op["id"])))
        self.c.gh = Mock(return_value=(0, ""))
        self.c.latest_sha = Mock(side_effect=AssertionError("Pinned project revision must be reused"))
        self.c.prepare_agent = Mock(side_effect=AssertionError("Healthy current agent must not be bootstrapped again"))
        self.c.commit_agent = Mock(side_effect=AssertionError("Old transaction must not be recommitted"))

    tearDown = TerminalSessionRenewalTests.tearDown

    def test_resume_prefers_current_terminal_then_probes_before_old_project(self):
        self.c.load_operation("codespace", resume=True)
        self.assertEqual(self.c.op["id"], NEW_ID)
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)
        self.c.do_codespace()
        self.assertEqual(self.events, [("broker", NEW_ID), ("probe", NEW_ID),
                                       ("project", OLD_ID), ("provision", OLD_ID)])
        self.c.ensure_master.assert_called_once_with(allow_login=False)
        self.c.prepare_agent.assert_not_called()
        self.c.commit_agent.assert_not_called()
        self.c.auth.assert_not_called()
        self.assertEqual(self.c.op["source_sha"], OLD_SOURCE)
        self.assertEqual(self.c.op["project_sha"], self.project["project_sha"])
        self.assertEqual(self.c.op["provision_runtime_sha"], OLD_SOURCE)
        self.assertEqual(self.c.op["terminal_probe_pending"], self.project["terminal_probe_pending"])
        self.assertEqual(self.credential_path.read_bytes(), self.credential_bytes)
        self.assertEqual(self.c.config["project_operation"], OLD_ID)
        self.assertEqual(self.c.config["active"]["operation"], NEW_ID)

    def test_failed_current_terminal_probe_blocks_project_resume(self):
        self.c.load_operation("codespace", resume=True)
        self.c.verify_terminal_command.side_effect = control.SetupError("TERMINAL_PROBE_PENDING")
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_PROBE_PENDING"):
            self.c.do_codespace()
        self.assertEqual(self.c.op["id"], NEW_ID)
        self.c.discover_project.assert_not_called()
        self.c.provision_watch.assert_not_called()
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)
        self.assertEqual(self.c.config["project_operation"], OLD_ID)

    def test_expired_current_agent_renews_then_preserves_pinned_project_continuation(self):
        self.c.load_operation("codespace", resume=True)
        active_bytes = self.active_path.read_bytes()
        self.status["expires_at"] = NOW - 1
        renewed_id = "f" * 32
        self.c.prepare_agent.side_effect = lambda broker: self.events.append(("bootstrap", self.c.op["id"]))
        def commit():
            self.events.append(("commit", self.c.op["id"]))
            self.c.op["agent_ready"] = True
            self.c.save()
        self.c.commit_agent.side_effect = commit
        self.c.remember_broker_variables = Mock()
        self.c.set_broker_variable = Mock()
        with patch.object(control.secrets, "token_hex", return_value=renewed_id):
            self.c.do_codespace()
        self.assertEqual(self.events, [("broker", NEW_ID), ("bootstrap", renewed_id),
                                       ("commit", renewed_id), ("probe", renewed_id),
                                       ("project", OLD_ID), ("provision", OLD_ID)])
        self.assertEqual(self.active_path.read_bytes(), active_bytes)
        renewed = control.read_json(self.base / "operations" / renewed_id / "operation.json")
        self.assertEqual(renewed["renewal_of"], NEW_ID)
        self.assertEqual(renewed["source_sha"], NEW_SOURCE)
        self.assertTrue(renewed["committed"])
        self.assertNotIn("project_sha", renewed)
        self.assertEqual(self.c.config["active"]["operation"], renewed_id)
        self.assertEqual(self.c.config["project_operation"], OLD_ID)
        self.assertEqual(self.c.op["id"], OLD_ID)
        self.assertEqual(self.c.op["project_sha"], self.project["project_sha"])
        self.assertEqual(self.c.op["provision_runtime_sha"], OLD_SOURCE)
        self.c.auth.assert_not_called()

    def test_inconsistent_active_receipt_fails_closed_in_both_saved_modes(self):
        self.active["broker_url"] = "https://aaris-turbo-unity-game-aris.other-account.workers.dev"
        control.atomic_json(self.active_path, self.active)
        for terminal_only in (False, True):
            with self.subTest(terminal_only=terminal_only):
                self.c.terminal_only = terminal_only
                with self.assertRaisesRegex(control.SetupError, "ACTIVE_TERMINAL_RECEIPT_INVALID"):
                    self.c.load_operation("codespace", resume=True)
                self.assertEqual(self.c.config["operation"], OLD_ID)
                self.assertEqual(self.old_path.read_bytes(), self.old_bytes)

    def test_uncommitted_pending_renewal_precedes_active_receipt(self):
        pending = {**self.active, "id": "f" * 32, "committed": False,
                   "agent_ready": False, "status": "PAUSED", "commit_requested": True}
        control.atomic_json(self.base / "operations" / pending["id"] / "operation.json", pending)
        self.c.config["operation"] = pending["id"]
        self.c.load_operation("codespace", resume=True)
        self.assertEqual(self.c.op, pending)
        self.assertEqual(self.c.config["active"]["operation"], NEW_ID)
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)

    def test_rebuild_journal_remains_authoritative_until_child_is_published(self):
        self.c.op["container_rebuild"] = {"machine_id": 42, "requested_at": NOW, "handover": "f" * 32}
        self.c.save()
        self.c.config["operation"] = NEW_ID
        self.c.op = copy.deepcopy(self.active)
        self.c.save()
        self.c.load_operation("codespace", resume=True)
        self.assertEqual(self.c.op["id"], OLD_ID)
        self.assertEqual(self.c.op["container_rebuild"]["handover"], "f" * 32)

    def test_project_reuses_verified_current_connection_with_audit(self):
        current_broker = "https://aaris-turbo-unity-game-aris.new-account.workers.dev"
        self.active.update(broker_url=current_broker, hosting_profile=str(self.base / "new-host-profile"))
        self.c.op = copy.deepcopy(self.active)
        self.assertTrue(self.c.restore_project_operation())
        self.assertEqual(self.c.op["broker_url"], current_broker)
        self.assertEqual(self.c.op["hosting_profile"], self.active["hosting_profile"])
        audit = self.c.op["project_connection_history"][-1]
        self.assertEqual(audit["verified_terminal_operation"], NEW_ID)
        self.assertEqual(audit["previous"]["broker_url"], BROKER)
        self.assertEqual(audit["previous"]["hosting_profile"], self.project["hosting_profile"])
        for key in ("id", "source_sha", "project_sha", "project_target", "provision_runtime_sha", "terminal_probe_pending"):
            self.assertEqual(self.c.op[key], self.project[key])
        self.assertEqual(self.credential_path.read_bytes(), self.credential_bytes)

    def test_numeric_host_disagreement_never_rebinds_project(self):
        self.c.op = {**self.active, "hosting_user_id": 24}
        with self.assertRaisesRegex(control.SetupError, "PROJECT_HOST_IDENTITY_CHANGED"):
            self.c.restore_project_operation()
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)

    def test_rebuild_child_owns_project_publication_and_new_helper_setup(self):
        self.c.op = {**self.active, "committed": False, "recovery_parent": OLD_ID,
                     "project_sha": self.project["project_sha"]}
        self.c.set_broker_variable = Mock()
        self.c.publish_connection(BROKER)
        self.assertEqual(self.c.config["project_operation"], NEW_ID)
        self.assertFalse(self.c.restore_project_operation())
        self.assertEqual(self.c.op["id"], NEW_ID)
        self.assertNotIn("provision_installed", self.c.op)
        self.assertNotIn("git_bridge_ready", self.c.op)
        self.assertEqual(self.old_path.read_bytes(), self.old_bytes)


if __name__ == "__main__":
    unittest.main()
