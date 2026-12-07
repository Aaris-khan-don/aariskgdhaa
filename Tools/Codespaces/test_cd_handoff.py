#!/usr/bin/env python3
"""A blank replacement host receives only external, project-scoped state."""
import base64
import hashlib
import io
import json
import os
from pathlib import Path
import shlex
import subprocess
import tempfile
import unittest
from unittest.mock import Mock

import cd_handoff
import switch_controller as control


class PortableResumeTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.phone = self.root / "phone"
        self.home = self.root / "new-host"
        self.home.mkdir()
        self.c = control.Controller(self.phone, control.Reporter(io.StringIO()))
        self.addCleanup(self.c.close)
        self.c.saved_handover = True
        self.op_id = "a" * 32
        self.target = control.DEFAULT_MAIN
        self.c.op = {"id": self.op_id, "command":"codespace", "machine":"new-host",
                     "hosting_profile":"new-auth", "project_target":self.target.receipt()}
        self.c.config["active"] = {"machine":"new-host"}
        self.c.gh_json = Mock(side_effect=self.github)
        self.c.runner.run = Mock(side_effect=self.ssh)
        self.note = "Continue the saved task.\nहैंडओवर\n"
        self.state_sha = "4" * 40

    def github(self, args, profile, **kwargs):
        self.assertEqual(profile, self.c.master())
        path = args[1]
        if "/git/ref/heads/" in path:
            ref = path.split("/git/ref/heads/")[1]
            self.assertIn(ref, ("main", cd_handoff.STATE_BRANCH))
            return {"object":{"sha":"3"*40 if ref == "main" else self.state_sha, "type":"commit"},
                    "ref":"refs/heads/"+ref}
        name = path.split("/contents/")[1].split("?")[0]
        self.assertIn(name, ("AGENTS.md","HANDOFF.md"))
        expected = "3"*40 if name == "AGENTS.md" else self.state_sha
        self.assertTrue(path.endswith("?ref="+expected))
        data = ("Repository instructions" if name == "AGENTS.md" else self.note).encode()
        return {"path": name, "type":"file", "encoding":"base64", "size":len(data),
                "sha":hashlib.sha1(b"blob "+str(len(data)).encode()+b"\0"+data).hexdigest(),
                "content":base64.b64encode(data).decode()}

    def ssh(self, argv, env, data, **kwargs):
        self.assertEqual(argv[:6], ["gh","codespace","ssh","-c","new-host","--"])
        self.assertEqual(env["GH_CONFIG_DIR"], "new-auth")
        # Run the real fixed receiver against a blank disposable home directory.
        p = subprocess.run(shlex.split(argv[6]), input=data, text=True, capture_output=True,
                           env={**os.environ,"HOME":str(self.home)},check=False)
        return p.returncode, p.stdout

    def test_new_host_reads_external_checkpoint_even_with_no_old_credentials(self):
        project = {"id":"b"*32, "command":"codespace", "committed":True, "project_sha":"2"*40,
                   "machine":"suspended-host", "phase":"PROJECT_PROVISION", "git_bridge_ready":True,
                   "agent_token":"private-fixture","project_target":self.target.receipt()}
        self.c.config["project_operation"] = project["id"]
        control.atomic_json(self.phone/"operations"/project["id"]/"operation.json",project)
        self.c.restore_handoff()
        self.assertEqual(self.c.op["project_sha"], "2"*40)
        current = self.home/".aaris-handoff"/"current"
        self.assertEqual((current/"HANDOFF.md").read_text(), self.note)
        data = json.loads((current/"checkpoint.json").read_text())
        self.assertEqual(data["phase"],"PROJECT_PROVISION")
        self.assertNotIn("git_bridge_ready",self.c.op)
        self.assertNotIn("private-fixture",str(list(data.values())))
        version = current.resolve()
        self.c.restore_handoff()
        self.assertEqual(current.resolve(),version)
        self.state_sha = "5"*40
        self.note = "Updated independent checkpoint"
        self.c.restore_handoff()
        self.assertNotEqual(current.resolve(),version)
        self.assertEqual((current/"HANDOFF.md").read_text(),self.note)

    def test_resume_proves_new_terminal_then_delivers_state_before_project_setup(self):
        self.c.op.update(hosting_login="new-owner", broker_url="https://aaris-turbo-unity-game-aris.test.workers.dev")
        self.c.request_json = Mock(return_value={"transaction_protocol": 1})
        self.c.ensure_master = Mock(return_value=True)
        steps = []
        for method in ("select_host", "ensure_terminal_broker", "renew_terminal_if_needed",
                       "prepare_agent", "commit_agent", "verify_terminal_command",
                       "remember_broker_variables", "publish_connection"):
            setattr(self.c, method, Mock(side_effect=lambda *args, name=method: steps.append(name)))
        original = self.c.runner.run.side_effect
        def deliver(*args, **kwargs):
            self.assertEqual(steps[-1], "publish_connection")
            steps.append("deliver")
            return original(*args, **kwargs)
        self.c.runner.run.side_effect = deliver
        self.c.latest_sha = Mock(return_value="2"*40)
        def project():
            self.assertEqual((self.home/".aaris-handoff/current/HANDOFF.md").read_text(), self.note)
            steps.append("project")
            raise control.SetupError("TEST_PROJECT_BOUNDARY")
        self.c.discover_project = Mock(side_effect=project)
        with self.assertRaisesRegex(control.SetupError, "TEST_PROJECT_BOUNDARY"):
            self.c.do_codespace()
        self.assertEqual(steps, ["select_host", "ensure_terminal_broker", "renew_terminal_if_needed",
                                 "prepare_agent", "commit_agent", "verify_terminal_command",
                                 "remember_broker_variables", "publish_connection", "deliver", "project"])

    def test_centrally_confirmed_predecessor_needs_no_ssh_or_old_credential_publication(self):
        self.c.op["agent_ready"] = True
        previous = dict(self.c.op)
        self.c.terminal_transaction = Mock(return_value={
            "state": "ready", "selected": True, "generation": 3, "active_generation": 3,
            "retired": False, "detach_pending": False})
        self.c.retire_superseded_candidate()
        self.assertFalse(self.c.op.get("committed"))
        self.assertNotIn("retirement", self.c.op)
        self.c.terminal_transaction.assert_called_once_with("status")
        self.c.runner.run.assert_not_called()
        self.assertEqual(self.c.op["id"], previous["id"])

    def test_transport_rejects_old_machine_before_running_gh(self):
        for args in (["codespace","ssh","-c","suspended-host","--","pwd"],
                     ["api","user/codespaces/suspended-host"], ["codespace","list"]):
            with self.subTest(args=args), self.assertRaisesRegex(control.SetupError,"SAVED_SELECTION_CHANGED"):
                self.c.gh(args,"old-auth")
        self.c.runner.run.assert_not_called()

    def test_lost_remote_ack_does_not_invent_delivery_or_advance_project(self):
        self.c.runner.run.side_effect = lambda *args, **kwargs: (0, "wrong digest")
        with self.assertRaisesRegex(control.SetupError,"DELIVERY_UNCONFIRMED"):
            self.c.restore_handoff()
        self.assertNotIn("handoff_digest",self.c.op)
        self.assertNotIn("project_sha",self.c.op)
        self.assertTrue(self.c.checkpoint_path(self.target).with_name("documents.json").is_file())

    def test_provider_content_tampering_is_detected_before_ssh(self):
        def broken(*args, **kwargs):
            r=self.github(*args, **kwargs)
            if "content" in r:
                r["sha"]="0"*40
            return r
        self.c.gh_json.side_effect=broken
        with self.assertRaisesRegex(control.SetupError,"SOURCE_INVALID"):
            self.c.restore_handoff()
        self.c.runner.run.assert_not_called()

    def test_foreign_project_checkpoint_does_not_supply_a_source_pin(self):
        wrong={**self.target.receipt(), "branch":"other"}
        control.atomic_json(self.c.checkpoint_path(self.target),{"target":wrong,"project_sha":"2"*40})
        with self.assertRaisesRegex(control.SetupError,"CHECKPOINT_INVALID"):
            self.c.restore_handoff()
        self.c.runner.run.assert_not_called()


if __name__=="__main__":
    unittest.main()
