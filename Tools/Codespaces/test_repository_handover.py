#!/usr/bin/env python3
"""Saved CD resume must not depend on access to a suspended predecessor."""
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import switch_controller as control


TXN = "a" * 32
BROKER = "https://aaris-turbo-unity-game-aris.saved-account.workers.dev"


class RepositoryHandoverTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aaris-repository-handover-", dir="/tmp")
        self.base = Path(self.temporary.name)
        self.c = control.Controller(self.base, control.Reporter(io.StringIO()))
        self.c.saved_handover = True
        self.c.op = {"id": TXN, "command": "codespace", "canonical": control.CANONICAL,
                     "machine": "new-machine", "broker_url": BROKER,
                     "source_sha": "b" * 40, "status": "RUNNING", "committed": False,
                     "hosting_login": "new-owner", "hosting_profile": str(self.base / "new-profile")}
        self.c.config["operation"] = TXN
        self.c.credentials()
        self.c.save()
        self.c.github_user = Mock(side_effect=AssertionError("No predecessor account access"))
        self.c.offline_host_state = Mock(side_effect=AssertionError("No predecessor account access"))
        self.c.auth = Mock(side_effect=AssertionError("No new login"))

    def tearDown(self):
        self.c.close()
        self.temporary.cleanup()

    def test_resume_enables_repository_handover_without_extra_flag(self):
        self.c.saved_handover = False
        self.c.read_codespace_selection = Mock(return_value={})
        self.c.load_operation = Mock()
        self.c.resume_pinned_runtime = Mock()
        self.c.do_codespace = Mock()
        self.c.execute("codespace", resume=True)
        self.assertTrue(self.c.saved_handover)
        self.assertFalse(self.c.terminal_only)
        self.assertFalse(self.c.detach_stale)
        self.c.do_codespace.assert_called_once_with()
        self.c.auth.assert_not_called()

    def test_resume_cannot_open_github_login_when_saved_auth_is_missing(self):
        self.c.github_user = Mock(return_value={})
        self.c.runner.run = Mock(side_effect=AssertionError("No device login"))
        with self.assertRaisesRegex(control.SetupError, "SAVED_GITHUB_AUTHORIZATION_REQUIRED_NO_LOGIN"):
            control.Controller.auth(self.c, self.base / "missing-profile")
        self.c.runner.run.assert_not_called()

    def test_empty_predecessor_drain_uses_only_new_host_and_broker(self):
        self.c.remote_transaction = Mock(side_effect=[
            {"state": "DRAINING", "drain_verified": True}, {"state": "READY"}])
        self.c.request_json = Mock(side_effect=AssertionError("No old credential or receipt needed"))
        self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        self.c.offline_host_state.assert_not_called()
        self.c.github_user.assert_not_called()

    def test_expired_cross_host_claims_detach_without_old_login_or_receipt(self):
        self.c.remote_transaction = Mock(side_effect=[
            {"state": "DRAINING", "drain_verified": False},
            {"state": "DRAINING", "drain_verified": True}, {"state": "READY"}])
        self.c.request_json = Mock(return_value={"transaction_id": TXN, "machine": "new-machine",
            "state": "draining", "selected": False, "expired_running_jobs": 2})
        snapshot = {"candidate": {"transaction_id": TXN, "machine": "new-machine", "generation": 1},
                    "previous": {"machine": "old-suspended-machine", "generation": 3},
                    "snapshot_sha256": "c" * 64}
        self.c.terminal_transaction = Mock(side_effect=[
            {"detach_protocol": 1, "eligible": True, "generation": 1, "snapshot": snapshot},
            {"detached": True, "receipt": {"unknown_jobs": 2, "abandoned_queued_jobs": 1}}])
        self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        calls = self.c.terminal_transaction.call_args_list
        self.assertEqual([c.args[0] for c in calls], ["inspect-detach", "detach-stale"])
        self.assertEqual(calls[1].kwargs, {"confirmation": "retain_outcome_unknown", "snapshot": snapshot})
        self.assertEqual(self.c.op["terminal_detach_intent"]["snapshot"], snapshot)
        self.c.github_user.assert_not_called()
        self.c.offline_host_state.assert_not_called()
        self.c.auth.assert_not_called()

    def test_late_expired_predecessor_is_reconciled_in_the_same_resume(self):
        self.c.remote_transaction = Mock(side_effect=[
            {"state": "DRAINING"},
            {"state": "RECONCILE_REQUIRED", "error": "JOB_COMPLETION_UNCONFIRMED"},
            {"abort_verified": False}])
        self.c.recover_expired_drain = Mock(return_value={"state": "READY"})
        with patch.object(control.time, "sleep"):
            self.c.commit_agent()
        self.assertEqual([call.args[0] for call in self.c.remote_transaction.call_args_list],
                         ["commit", "status", "inspect-abort"])
        self.c.recover_expired_drain.assert_called_once_with()
        self.assertTrue(self.c.op["agent_ready"])
        self.c.offline_host_state.assert_not_called()

    def test_ineligible_predecessor_never_falls_back_to_old_account_login(self):
        self.c.remote_transaction = Mock(return_value={"state": "DRAINING", "drain_verified": False})
        self.c.request_json = Mock(return_value={"transaction_id": TXN, "machine": "new-machine",
            "state": "draining", "selected": False, "expired_running_jobs": 1})
        self.c.terminal_transaction = Mock(return_value={"detach_protocol": 1, "eligible": False,
                                                         "reason": "previous_agent_live"})
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_DETACH_NOT_ELIGIBLE"):
            self.c.recover_expired_drain()
        self.assertNotIn("terminal_detach_intent", self.c.op)
        self.c.github_user.assert_not_called()
        self.c.offline_host_state.assert_not_called()
        self.c.auth.assert_not_called()

    def test_lost_detachment_is_reconciled_before_empty_drain(self):
        self.c.op["terminal_detach_intent"] = {"confirmation": "retain_outcome_unknown", "snapshot": {
            "candidate": {"transaction_id": TXN, "machine": "new-machine"}}}
        order = []
        self.c.detach_previous_terminal = Mock(side_effect=lambda: order.append("saved-detach"))
        def remote(action):
            order.append(action)
            return {"state": "DRAINING", "drain_verified": True} if action == "recheck-drain" else {"state": "READY"}
        self.c.remote_transaction = Mock(side_effect=remote)
        self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        self.assertEqual(order, ["saved-detach", "recheck-drain", "resume"])
        self.c.offline_host_state.assert_not_called()

    def test_superseded_candidate_finishes_saved_detach_before_abort(self):
        self.c.op["terminal_detach_intent"] = {"confirmation": "retain_outcome_unknown", "snapshot": {
            "candidate": {"transaction_id": TXN, "machine": "new-machine"}}}
        identity = {"ok": True, "machine": "new-machine", "transaction_id": TXN,
                    "generation": 1, "active_generation": 0, "selected": False}
        responses = iter([dict(identity, state="draining", detach_pending=True),
                          dict(identity, state="draining", detach_pending=False),
                          dict(identity, state="aborted", detach_pending=False)])
        order = []
        def transaction(action):
            order.append(action)
            return next(responses)
        self.c.terminal_transaction = Mock(side_effect=transaction)
        self.c.detach_previous_terminal = Mock(side_effect=lambda: order.append("saved-detach"))
        before = self.c.secrets_file().read_bytes()
        self.c.retire_superseded_candidate()
        self.assertEqual(order, ["status", "saved-detach", "status", "abort"])
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.secrets_file().read_bytes(), before)
        self.c.github_user.assert_not_called()

    def test_pending_detach_without_saved_snapshot_cannot_be_aborted(self):
        self.c.terminal_transaction = Mock(return_value={"ok": True, "machine": "new-machine",
            "transaction_id": TXN, "generation": 1, "active_generation": 0,
            "selected": False, "state": "draining", "detach_pending": True})
        with self.assertRaisesRegex(control.SetupError, "PENDING_HANDOVER_ALREADY_ACTIVE_OR_UNKNOWN"):
            self.c.retire_superseded_candidate()
        self.assertEqual(self.c.terminal_transaction.call_count, 1)
        self.assertNotEqual(self.c.op["status"], "CANCELLED")


if __name__ == "__main__":
    unittest.main()
