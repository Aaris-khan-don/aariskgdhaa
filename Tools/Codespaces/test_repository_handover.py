#!/usr/bin/env python3
"""Saved CD resume must not depend on access to a suspended predecessor."""
import io
import json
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

    def inspection(self, reason, *, claims=True):
        return {"ok": True, "transaction_id": TXN, "machine": "new-machine",
                "generation": 1, "detach_protocol": 1, "reason": reason,
                "eligible": reason == "ELIGIBLE",
                "snapshot": {"candidate": {"transaction_id": TXN, "machine": "new-machine", "generation": 1},
                             "previous": {"machine": "old-machine", "generation": 2},
                             "claims": [{"id": "lost"}] if claims else [],
                             "snapshot_sha256": "d" * 64}}

    def blocked_drain(self):
        self.c.request_json = Mock(return_value={"transaction_id": TXN, "machine": "new-machine",
            "state": "draining", "selected": False, "expired_running_jobs": 1})
        self.c.remote_transaction = Mock(side_effect=[
            {"state": "RECONCILE_REQUIRED"}, {"state": "DRAINING", "drain_verified": True}, {"state": "READY"}])

    def test_fresh_heartbeat_after_stop_waits_for_current_eligible_proof(self):
        self.blocked_drain()
        fresh = self.inspection("PREVIOUS_AGENT_NOT_STALE")
        fresh["snapshot"]["snapshot_sha256"] = "a" * 64
        eligible = self.inspection("ELIGIBLE")
        self.c.terminal_transaction = Mock(side_effect=[
            fresh, self.inspection("RUNNING_JOB_NOT_EXPIRED"), eligible,
            {"detached": True, "receipt": {"unknown_jobs": 1}}])
        with patch.object(control.time, "sleep") as sleep:
            self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        self.assertEqual(sleep.call_count, 2)
        self.assertEqual([call.args[0] for call in self.c.terminal_transaction.call_args_list],
                         ["inspect-detach"] * 3 + ["detach-stale"])
        self.assertEqual(self.c.op["terminal_detach_intent"]["snapshot"], eligible["snapshot"])
        self.assertEqual([call.args[0] for call in self.c.remote_transaction.call_args_list],
                         ["recheck-drain", "recheck-drain", "resume"])
        self.c.offline_host_state.assert_not_called()

    def test_live_predecessor_is_never_detached_by_local_timeout(self):
        for reason, code in [("PREVIOUS_AGENT_NOT_STALE", "TERMINAL_PREVIOUS_AGENT_ONLINE"),
                             ("RUNNING_JOB_NOT_EXPIRED", "TERMINAL_PREVIOUS_JOB_PENDING")]:
            with self.subTest(reason=reason):
                self.blocked_drain()
                self.c.terminal_transaction = Mock(return_value=self.inspection(reason))
                with patch.object(control, "HANDOVER_RECHECK_SECONDS", 0), self.assertRaisesRegex(control.SetupError, code) as exc:
                    self.c.recover_expired_drain()
                self.assertEqual(exc.exception.rc, 75)
                self.c.terminal_transaction.assert_called_once_with("inspect-detach")
                self.c.remote_transaction.assert_called_once_with("recheck-drain")
                self.assertNotIn("terminal_detach_intent", self.c.op)
                self.c.auth.assert_not_called()

    def test_late_completion_goes_through_locked_drain_without_retirement(self):
        for reason in ("PREVIOUS_AGENT_NOT_STALE", "DRAIN_ALREADY_EMPTY"):
            with self.subTest(reason=reason):
                self.blocked_drain()
                self.c.terminal_transaction = Mock(side_effect=[
                    self.inspection("PREVIOUS_AGENT_NOT_STALE"), self.inspection(reason, claims=False)])
                with patch.object(control.time, "sleep"):
                    self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
                self.assertEqual([c.args[0] for c in self.c.terminal_transaction.call_args_list],
                                 ["inspect-detach", "inspect-detach"])
                self.assertEqual([c.args[0] for c in self.c.remote_transaction.call_args_list],
                                 ["recheck-drain", "recheck-drain", "resume"])
                self.assertNotIn("terminal_detach_intent", self.c.op)

    def test_empty_snapshot_alone_does_not_reopen_journal(self):
        self.blocked_drain()
        self.c.remote_transaction = Mock(return_value={"state": "RECONCILE_REQUIRED"})
        self.c.terminal_transaction = Mock(return_value=self.inspection("DRAIN_ALREADY_EMPTY", claims=False))
        self.assertIsNone(self.c.recover_expired_drain())
        self.assertEqual([c.args[0] for c in self.c.remote_transaction.call_args_list], ["recheck-drain"] * 2)
        self.assertNotIn("terminal_detach_intent", self.c.op)

    def test_changed_identity_or_fence_stops_recheck_without_detach(self):
        wrong = self.inspection("PREVIOUS_AGENT_NOT_STALE")
        wrong["snapshot"]["candidate"]["machine"] = "other-machine"
        for conflict in (wrong, self.inspection("ACTIVE_TARGET_CHANGED"), self.inspection("DRAIN_FENCE_CHANGED")):
            self.c.terminal_transaction = Mock(side_effect=[self.inspection("PREVIOUS_AGENT_NOT_STALE"), conflict])
            with patch.object(control.time, "sleep"), self.assertRaisesRegex(control.SetupError, "TERMINAL_DETACH_"):
                self.c.detach_previous_terminal()
            self.assertNotIn("terminal_detach_intent", self.c.op)
            self.assertEqual([call.args[0] for call in self.c.terminal_transaction.call_args_list], ["inspect-detach"] * 2)

    def test_ssh_lost_after_request_reads_only_the_selected_journal(self):
        receipt = json.dumps({"transaction_id": TXN, "machine": "new-machine", "state": "READY"})
        for action in ("commit", "resume"):
            with self.subTest(action=action):
                lost = (1, "TURBO_TRANSACTION_READY") if action == "commit" else control.SetupError("TRANSPORT_OUTCOME_UNCONFIRMED")
                self.c.gh = Mock(side_effect=[lost, (0, receipt)])
                self.assertEqual(self.c.remote_transaction(action)["state"], "READY")
                first, second = self.c.gh.call_args_list
                for call in (first, second):
                    self.assertEqual(call.args[0][:4], ["codespace", "ssh", "-c", "new-machine"])
                    self.assertEqual(call.kwargs["transport_limit"], 45)
                    self.assertIn(TXN, call.args[0][-1])
                self.assertIn("--" + action, first.args[0][-1])
                self.assertIn("--status", second.args[0][-1])
                self.assertNotIn("--" + action, second.args[0][-1])

    def test_lost_ssh_reply_cannot_accept_another_receipt_or_retry_commit(self):
        for changed in ({"machine": "other-machine"}, {"transaction_id": "b" * 32}):
            receipt = dict({"transaction_id": TXN, "machine": "new-machine", "state": "READY"}, **changed)
            self.c.gh = Mock(side_effect=[(1, ""), (0, json.dumps(receipt))])
            self.c.op.pop("commit_requested", None)
            with self.assertRaises(control.SetupError):
                self.c.commit_agent()
            self.assertTrue(self.c.op["commit_requested"])
            self.assertNotIn("agent_ready", self.c.op)
            self.assertEqual(sum("--commit" in c.args[0][-1] for c in self.c.gh.call_args_list), 1)
            self.assertEqual(self.c.gh.call_count, 2)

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
