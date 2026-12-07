#!/usr/bin/env python3
"""Offline failure/recovery tests; no accounts, deployment or Unity license used."""
import io
import base64
import json
import os
from pathlib import Path
import shlex
import signal
import subprocess
import sys
import tempfile
import types
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import switch_controller as control

OLD = "https://aaris-turbo-unity-game-aris.old-account.workers.dev"
NEW = "https://aaris-turbo-unity-game-aris.new-account.workers.dev"
TXN = "a" * 32
SHA = "b" * 40


def variable_api_response(args, values):
    endpoint = f"repos/{control.CANONICAL}/actions/variables/"
    assert args[2].startswith(endpoint)
    name = args[2].removeprefix(endpoint)
    if name not in values:
        return 1, "HTTP/2.0 404 Not Found\nContent-Type: application/json\r\n\r\n{}gh: Not Found (HTTP 404)\n"
    body = json.dumps({"name": name, "value": values[name]})
    return 0, "HTTP/2.0 200 OK\nContent-Type: application/json\r\n\r\n" + body


class ControllerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.base = Path(self.tmp.name)
        self.output = io.StringIO()
        self.c = control.Controller(self.base / "config", control.Reporter(self.output))
        self.c.op = {"id": TXN, "command": "cf", "canonical": control.CANONICAL,
                     "source_sha": SHA, "project_sha": "c" * 40,
                     "status": "RUNNING", "committed": False}
        self.c.config["operation"] = TXN
        self.c.save()

    def tearDown(self):
        self.c.close()
        self.tmp.cleanup()

    def pre_agent_failure_fixture(self, *, unknown=False, conclusion="failure", changes=None, metadata_changes=None):
        profile=self.c.base/"operations"/TXN/"github-staging"
        profile.mkdir(parents=True,exist_ok=True)
        (profile/"hosts.yml").write_text("fixture-private-host-token")
        self.c.op.update(command="codespace",machine="new",hosting_login="hosting-account",hosting_profile=str(profile),
                         dispatch_sent=True,credential_staged=True,credential_secret="AARIS_STAGE_"+TXN.upper())
        self.c.credentials();self.c.save()
        receipt={"version":1,"canonical":control.CANONICAL,"repository_id":control.REPOSITORY_ID,
                 "actor_id":control.OWNER_ID,"transaction_id":TXN,"source_sha":SHA,
                 "hosting_login":"hosting-account","machine":None,"agent_prepare_sent":False,
                 "create_outcome":"UNKNOWN" if unknown else "REJECTED","start_outcome":"NOT_REQUESTED",
                 "retry_safe":not unknown,"error":"TURBO_PROVIDER_REQUEST_REJECTED","http_status":403,
                 **(changes or {})}
        encoded=base64.urlsafe_b64encode(json.dumps(receipt).encode()).decode().rstrip("=")
        logs="runner TURBO_PRE_AGENT_FAILURE="+encoded+"\nrunner TURBO_PROVIDER_REQUEST_REJECTED\nrunner TURBO_HTTP_STATUS=403\n"
        metadata={"id":123,"event":"workflow_dispatch","head_branch":"main",
                  "path":".github/workflows/aaris-turbo-bootstrap.yml","repository":{"id":control.REPOSITORY_ID},
                  "actor":{"id":control.OWNER_ID},**(metadata_changes or {})}
        self.c.stage_credential=Mock()
        self.c.find_run=Mock(return_value={"databaseId":123,"status":"completed","conclusion":conclusion})
        self.c.gh=Mock(return_value=(0,logs))
        self.c.gh_json=Mock(return_value=metadata)
        self.c.remote_transaction=Mock(side_effect=AssertionError("No agent grant was requested"))
        return logs,profile

    def test_definite_quota_failure_allows_next_cd_to_reselect_without_duplicate_dispatch(self):
        logs,profile=self.pre_agent_failure_fixture()
        self.c.config["active"]={"machine":"preserved-machine","broker_url":OLD}
        with self.assertRaisesRegex(control.SetupError,"TURBO_PROVIDER_REQUEST_REJECTED"):
            self.c.prepare_agent(NEW)
        self.assertEqual(self.c.op["status"],"CANCELLED")
        self.assertEqual(self.c.config["active"]["machine"],"preserved-machine")
        self.assertFalse(profile.exists())
        self.assertFalse(self.c.secrets_file().exists())
        calls=list(self.c.gh.call_args_list)
        self.assertFalse(any(c.args[0][:2] in (["workflow","run"],["run","cancel"]) for c in calls))
        self.c.load_operation("codespace")
        self.assertNotEqual(self.c.op["id"],TXN)
        self.c.auth=Mock(return_value="different-host")
        self.c.machines=Mock(return_value=[])
        self.c.select_host()
        self.assertEqual(self.c.op["hosting_login"],"different-host")
        self.assertEqual(self.c.op["machine"],"new")

    def test_unknown_create_receipt_cannot_clear_or_replay_on_cancel(self):
        logs,profile=self.pre_agent_failure_fixture(unknown=True)
        private=self.c.secrets_file().read_bytes()
        with self.assertRaises(control.SetupError):
            self.c.prepare_agent(NEW)
        self.assertEqual(self.c.op["status"],"RECONCILE_REQUIRED")
        before=self.c.gh.call_count
        self.c.cancel()
        self.assertEqual(self.c.gh.call_count,before)
        self.assertEqual(self.c.op["status"],"RECONCILE_REQUIRED")
        self.assertEqual(self.c.secrets_file().read_bytes(),private)
        self.assertTrue(profile.is_dir())
        self.assertFalse(any(c.args[0][:2]==["workflow","run"] for c in self.c.gh.call_args_list))

    def test_wrong_failure_receipt_or_workflow_cannot_authorize_cleanup(self):
        cases=[({"transaction_id":"d"*32},None),({"source_sha":"e"*40},None),
               ({"hosting_login":"other-host"},None),({"repository_id":1},None),
               ({"agent_prepare_sent":True},None),({"retry_safe":True,"create_outcome":"UNKNOWN"},None),
               (None,{"actor":{"id":1}}),(None,{"repository":{"id":1}}),
               (None,{"path":".github/workflows/untrusted.yml"}),(None,{"event":"issue_comment"})]
        for changes,metadata in cases:
            with self.subTest(changes=changes,metadata=metadata):
                logs,profile=self.pre_agent_failure_fixture(changes=changes,metadata_changes=metadata)
                with self.assertRaises(control.SetupError):
                    self.c.prepare_agent(NEW)
                self.assertNotIn("pre_agent_failure_safe",self.c.op)
                self.assertTrue(profile.exists())
                self.assertTrue(self.c.secrets_file().exists())

    def test_cancelled_workflow_does_not_make_receipt_authoritative(self):
        logs,profile=self.pre_agent_failure_fixture(conclusion="cancelled")
        with self.assertRaises(control.SetupError):
            self.c.prepare_agent(NEW)
        self.c.gh_json.assert_not_called()
        self.assertTrue(profile.exists())
        self.assertNotIn("pre_agent_failure_safe",self.c.op)

    def test_cf_saves_new_account_without_contacting_old_codespace_or_github(self):
        self.c.op["candidate"] = {"broker_url": NEW, "account_id": "f" * 32}
        self.c.config["active"] = {"machine": "old-machine", "broker_url": OLD}
        old_cleanup = {"kind": "secret", "name": "AARIS_STAGE_" + TXN.upper()}
        self.c.config["cleanup"] = [old_cleanup]
        self.c.gh = Mock(side_effect=AssertionError("CF must be independent of GitHub"))
        self.c.cf_prepare = Mock()
        self.c.prepare_agent = Mock(side_effect=AssertionError("Agent handover belongs to CD"))
        self.c.runner.run = Mock(return_value=(0, ""))
        self.c.do_cf()
        self.assertEqual(self.c.op["status"], "COMPLETE")
        self.assertEqual(self.c.config["active"]["machine"], "old-machine")
        self.assertEqual(self.c.config["desired_broker"]["broker_url"], NEW)
        self.assertEqual(self.c.config["desired_broker"]["state"], "CF_READY_CODESPACE_PENDING")
        self.assertEqual(self.c.config["cleanup"], [old_cleanup])
        self.c.gh.assert_not_called()
        self.c.prepare_agent.assert_not_called()

    def test_atomic_state_rejects_symlink_and_preserves_previous(self):
        target = self.base / "untouched.json"
        target.write_text('{"active":"old"}')
        link = self.base / "config" / "unsafe.json"
        link.symlink_to(target)
        with self.assertRaises(control.SetupError):
            control.atomic_json(link, {"active": "new"})
        self.assertEqual(json.loads(target.read_text()), {"active": "old"})
        control.atomic_json(self.c.config_file, self.c.config)
        self.assertEqual(self.c.config_file.stat().st_mode & 0o777, 0o600)

    def test_lock_is_exclusive_released_and_not_inherited(self):
        first = control.Lock(self.base / "switch.lock")
        second = control.Lock(self.base / "switch.lock")
        try:
            self.assertTrue(first.acquire())
            self.assertFalse(os.get_inheritable(first.fd))
            self.assertFalse(second.acquire())
            first.close()
            self.assertTrue(second.acquire())
            self.assertTrue((self.base / "switch.lock").exists())
        finally:
            first.close()
            second.close()

    def test_error_box_contains_only_safe_events_not_oauth_or_raw_logs(self):
        self.c.runner_event("AARIS_CF_BROWSER_LOGIN_STARTED")
        self.c.runner_event("AARIS_CF_AUTH_URL=https://dash.cloudflare.com/oauth2/device?user_code=SECRET-CODE")
        self.c.runner_event("AARIS_CF_SECRETACCESSTOKEN")
        self.c.runner_event("\x1b[31mPASSWORD=private")
        self.c.reporter.error(control.SetupError("NETWORK_RETRY_REQUIRED", rc=1, http=503))
        box = self.output.getvalue().split("--- COPY FOR CHATGPT ---", 1)[1]
        self.assertIn("http_status=503", box)
        self.assertIn("AARIS_CF_BROWSER_LOGIN_STARTED", box)
        for secret in ("SECRET-CODE", "SECRETACCESSTOKEN", "PASSWORD", "https://", "\x1b"):
            self.assertNotIn(secret, box)

    def test_profiles_do_not_inherit_alternate_host_or_global_token(self):
        with patch.dict(os.environ, {"GH_HOST": "other.example", "GH_ENTERPRISE_TOKEN": "private", "GH_TOKEN": "private"}):
            env = self.c.profile_env("staged")
        self.assertEqual(env["GH_HOST"], "github.com")
        self.assertEqual(env["GH_CONFIG_DIR"], "staged")
        self.assertNotIn("GH_TOKEN", env)
        self.assertNotIn("GH_ENTERPRISE_TOKEN", env)

    def test_github_web_login_has_a_writable_profile_local_git_config(self):
        profile = self.base / "github-profile"
        self.c.github_user = Mock(return_value={"id": control.OWNER_ID, "login": control.DEFAULT_MAIN.owner})
        def login(args, *, env, interactive):
            self.assertTrue(interactive)
            self.assertEqual(Path(env["GIT_CONFIG_GLOBAL"]), profile / "gitconfig")
            subprocess.run(["git", "config", "--global", "credential.helper", "test-fixture"],
                           env=env, check=True, capture_output=True)
            return 0, ""
        self.c.runner.run = Mock(side_effect=login)
        with patch.dict(os.environ, {"GIT_CONFIG_GLOBAL": "/dev/null"}):
            self.c.auth(profile, owner=control.DEFAULT_MAIN.owner, fresh=True)
        self.assertIn("test-fixture", (profile / "gitconfig").read_text())
        self.assertEqual((profile / "gitconfig").stat().st_mode & 0o777, 0o600)

    def test_cd_auth_opens_official_device_page_and_keeps_approval_in_browser(self):
        profile = self.base / "github-host"
        self.c.github_user = Mock(return_value={"id": 12345, "login": "hosting-owner"})

        def gh_login(args, *, env, on_line):
            self.assertEqual(args[:3], ["gh", "auth", "login"])
            self.assertIn("codespace,repo", args)
            self.assertEqual(env["GH_PROMPT_DISABLED"], "1")
            self.assertEqual(env["GH_CONFIG_DIR"], str(profile))
            self.assertNotIn("GH_TOKEN", env)
            self.assertNotIn("GH_DEBUG", env)
            on_line("! First copy your one-time code: TEST-1234")
            on_line("Open this URL to continue in your web browser: https://example.org/login/device")
            on_line("token=private-fixture")
            on_line("Open this URL to continue in your web browser: " + control.GITHUB_DEVICE_URL)
            return 0, ""

        self.c.runner.run = Mock(side_effect=gh_login)
        with patch.dict(os.environ, {"GH_TOKEN": "current-main-session", "GH_DEBUG": "api"}), \
                patch.object(control.shutil, "which", return_value="/termux/bin/termux-open-url"), \
                patch.object(control.subprocess, "run") as opener:
            self.assertEqual(self.c.auth(profile, fresh=True, automatic_browser=True), "hosting-owner")
        opener.assert_called_once()
        self.assertEqual(opener.call_args.args[0], ["/termux/bin/termux-open-url", control.GITHUB_DEVICE_URL])
        self.assertIn("TEST-1234", self.output.getvalue())
        self.assertNotIn("private-fixture", self.output.getvalue())
        self.assertNotIn("example.org", self.output.getvalue())

    def mock_codespaces_login(self):
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.do_codespace = Mock(side_effect=AssertionError("Separate setup requires CD --resume"))
        self.c.request_json = Mock(side_effect=AssertionError("CD selection does not contact Cloudflare"))

        def login(profile, *, fresh, automatic_browser):
            self.assertTrue(automatic_browser)
            profile.mkdir(parents=True, exist_ok=True)
            (profile / "hosts.yml").write_text("private fixture")
            self.c.verified_users[str(profile)] = {"id": 12345, "login": "hosting-owner"}
            return "hosting-owner"

        self.c.auth = Mock(side_effect=login)

    def codespace_fixture(self, name="exact-machine", state="Available", **fields):
        return {"id": 987, "name": name, "state": state, "owner": {"id": 12345, "login": "hosting-owner"},
                "repository": {"id": control.REPOSITORY_ID, "full_name": control.CANONICAL}, **fields}

    def test_cd_selects_existing_codespace_across_pages_before_provisioning(self):
        self.mock_codespaces_login()
        self.c.config["active"] = {"machine": "keep-old-machine", "broker_url": OLD}
        self.c.save()
        stopped = self.codespace_fixture("stopped-machine", "Shutdown", last_used_at="2026-11-28T12:00:00Z")
        running = self.codespace_fixture("available-machine", last_used_at="2026-11-26T12:00:00Z")

        def gh(args, profile, **kwargs):
            self.c.auth.assert_called_once()
            self.assertEqual(args[:4], ["api", "--paginate", "user/codespaces?per_page=100", "--jq"])
            self.assertEqual(profile, self.c.auth.call_args.args[0])
            return 0, json.dumps([stopped]) + "\n" + json.dumps([running]) + "\n"

        self.c.gh = Mock(side_effect=gh)
        self.c.execute("codespace")
        selection = self.c.read_codespace_selection("codespace_selected")
        self.assertEqual(selection["machine"], "available-machine")
        self.assertEqual(selection["hosting_login"], "hosting-owner")
        self.assertEqual(selection["phase"], "CODESPACE_ACCOUNT_CONNECTED")
        self.assertFalse(selection["created_codespace"])
        self.assertEqual(self.c.config["active"]["machine"], "keep-old-machine")
        self.assertEqual(self.c.config["operation"], TXN)
        self.assertFalse(self.c.selection_path(selection["id"]).with_name("operation.json").exists())
        self.assertIn("Codespaces account connected", self.output.getvalue())
        self.c.gh.assert_called_once()
        self.c.do_codespace.assert_not_called()

    def test_cd_creates_one_codespace_and_succeeds_while_github_is_provisioning(self):
        self.mock_codespaces_login()

        def gh(args, profile, **kwargs):
            self.assertEqual(profile, self.c.auth.call_args.args[0])
            if "--paginate" in args:
                return 0, "[]\n"
            if ".sha" in args:
                self.assertIn("?ref=" + SHA, args[1])
                return 0, control.MINIMAL_DEVCONTAINER_BLOB + "\n"
            self.assertEqual(args, ["api", "--method", "POST", "--include", "user/codespaces", "--input", "-"])
            request = json.loads(kwargs["data"])
            self.assertEqual(request["repository_id"], control.REPOSITORY_ID)
            self.assertEqual(request["ref"], SHA)
            self.assertEqual(request["devcontainer_path"], control.MINIMAL_DEVCONTAINER)
            self.assertRegex(request["display_name"], r"^aaris-setup-[0-9a-f]{16}$")
            journal = control.read_json(self.c.selection_path(self.c.op["id"]))
            self.assertEqual(journal["create_display_name"], request["display_name"])
            created = self.codespace_fixture("fresh-machine", "Provisioning")
            return 0, "HTTP/2.0 201 Created\nContent-Type: application/json\r\n\r\n" + json.dumps(created)

        self.c.gh = Mock(side_effect=gh)
        self.c.execute("codespace")
        selection = self.c.read_codespace_selection("codespace_selected")
        self.assertEqual(selection["machine"], "fresh-machine")
        self.assertEqual(selection["machine_state"], "Provisioning")
        self.assertTrue(selection["created_codespace"])
        self.assertEqual(self.c.gh.call_count, 3)
        self.c.do_codespace.assert_not_called()

    def test_cd_reconciles_one_lost_creation_reply_on_the_same_account(self):
        self.mock_codespaces_login()
        created = None
        listed = []

        def gh(args, profile, **kwargs):
            nonlocal created
            if "--paginate" in args:
                return 0, json.dumps(listed)
            if ".sha" in args:
                return 0, control.MINIMAL_DEVCONTAINER_BLOB
            self.assertIsNone(created)
            display = json.loads(kwargs["data"])["display_name"]
            created = self.codespace_fixture("accepted-machine", "Provisioning", display_name=display)
            raise control.SetupError("TRANSPORT_OUTCOME_UNCONFIRMED", rc=75)

        self.c.gh = Mock(side_effect=gh)
        with self.assertRaisesRegex(control.SetupError, "CODESPACE_CREATE_CONFIRMATION_PENDING"):
            self.c.execute("codespace")
        attempt = self.c.read_codespace_selection("codespace_selection_operation")
        self.assertEqual(attempt["phase"], "CODESPACE_CREATE_REQUESTED")
        self.assertNotIn("codespace_selected", self.c.config)
        self.c.lock.close()
        listed.append(created)
        self.c.execute("codespace")
        selection = self.c.read_codespace_selection("codespace_selected")
        self.assertEqual(selection["id"], attempt["id"])
        self.assertEqual(selection["machine"], "accepted-machine")
        self.assertTrue(selection["created_codespace"])
        self.assertFalse(self.c.auth.call_args.kwargs["fresh"])
        self.assertEqual(sum("POST" in call.args[0] for call in self.c.gh.call_args_list), 1)

    def test_cd_rejects_codespace_inventory_from_another_owner(self):
        self.mock_codespaces_login()
        wrong = self.codespace_fixture(owner={"id": 99999, "login": "someone-else"})
        self.c.gh = Mock(return_value=(0, json.dumps([wrong])))
        with self.assertRaisesRegex(control.SetupError, "CODESPACE_OWNER_OR_IDENTITY_UNCONFIRMED"):
            self.c.execute("codespace")
        self.c.gh.assert_called_once()
        self.assertNotIn("codespace_selected", self.c.config)

    def test_cd_resume_uses_the_saved_selection_and_keeps_it_after_setup_failure(self):
        self.mock_codespaces_login()
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        self.c.gh = Mock(return_value=(0, json.dumps([self.codespace_fixture()])))
        self.c.execute("codespace")
        selected = self.c.read_codespace_selection("codespace_selected")
        self.c.lock.close()
        self.c.do_codespace.side_effect = control.SetupError("FIXTURE_SETUP_FAILED")
        with self.assertRaisesRegex(control.SetupError, "FIXTURE_SETUP_FAILED"):
            self.c.execute("codespace", resume=True)
        self.assertEqual(self.c.op["command"], "codespace")
        self.assertEqual(self.c.op["id"], selected["id"])
        self.assertEqual(self.c.op["machine"], selected["machine"])
        self.assertEqual(self.c.op["hosting_profile"], selected["hosting_profile"])
        self.c.cancel()
        self.assertEqual(self.c.read_codespace_selection("codespace_selected"), selected)
        self.assertTrue((Path(selected["hosting_profile"]) / "hosts.yml").is_file())
        self.c.auth.assert_called_once()

    def test_authenticated_redirect_is_not_followed(self):
        handler = control.NoRedirect()
        request = control.urllib.request.Request(OLD, headers={"Authorization": "Bearer private"})
        self.assertIsNone(handler.redirect_request(request, None, 302, "Found", {}, "https://other.example"))

    def test_upgrade_keeps_failed_predeploy_operation_and_worker_sha(self):
        self.c.credentials()
        old_sha = "2c81c2853955ee47a6b26414c7ab0d277665a100"
        self.c.op.update(source_sha=old_sha, phase="CF_PREPARE", status="PAUSED",
                         last_error="CF_PREPARATION_FAILED", cf_preparation_started=True)
        directory = self.base / "runner" / "operations" / TXN
        directory.mkdir(parents=True)
        control.atomic_json(directory / "plan.json", {"source_sha": old_sha, "operation_id": TXN})
        (directory / "linux_deploy.private.log").write_text(
            "AARIS_CF_DEPLOY_PREFLIGHT_PASSED\nAARIS_CF_BROWSER_LOGIN_FAILED\n")
        with patch.dict(os.environ, {"AARIS_CF_RUNNER_STATE": str(self.base / "runner")}):
            self.assertTrue(self.c.can_upgrade_cf_preparation(old_sha))
            control.atomic_json(directory / "phase.json", {"state": "DEPLOY_REQUESTED"})
            self.assertFalse(self.c.can_upgrade_cf_preparation(old_sha))
            (directory / "phase.json").unlink()
            self.c.installed_sha = Mock(return_value=SHA)
            self.c.resume_pinned_runtime("cf", False)
        self.assertEqual(self.c.op["id"], TXN)
        self.assertEqual(self.c.op["source_sha"], old_sha)
        self.assertEqual(self.c.op["runtime_sha"], SHA)

    def test_upgrade_recovers_pre_deploy_guest_failure_of_previous_speed_release(self):
        old_sha = "69bdf4b44017dad0aa8944802f5b799a9ea3fb2a"
        self.c.op.update(source_sha=old_sha, phase="CF_PREPARE", status="PAUSED",
                         last_error="CF_PREPARATION_FAILED", cf_preparation_started=True)
        directory = self.base / "runner" / "operations" / TXN
        directory.mkdir(parents=True)
        (directory / "linux_packages.private.log").write_text("fixture shell unavailable")
        with patch.dict(os.environ, {"AARIS_CF_RUNNER_STATE": str(self.base / "runner")}):
            self.assertTrue(self.c.can_upgrade_cf_preparation(old_sha))
            control.atomic_json(directory / "result.json", {"state": "CF_DEPLOYED_DO_PROBE_PENDING"})
            self.assertFalse(self.c.can_upgrade_cf_preparation(old_sha))

    def test_upgrade_recovers_previous_typed_login_failure_without_retargeting_worker(self):
        self.c.credentials()
        previous = "ab7067b6bbcaba06e58e3f639cc5438b02d17dc6"
        self.c.op.update(source_sha=SHA, runtime_sha=previous, phase="CF_PREPARE",
                         status="PAUSED", last_error="CF_LOGIN_PROVIDER_REJECTED", cf_preparation_started=True)
        directory = self.base / "runner" / "operations" / TXN
        directory.mkdir(parents=True)
        control.atomic_json(directory / "plan.json", {"source_sha": SHA, "operation_id": TXN})
        (directory / "linux_deploy.private.log").write_text("AARIS_CF_BROWSER_LOGIN_FAILED\n")
        with patch.dict(os.environ, {"AARIS_CF_RUNNER_STATE": str(self.base / "runner")}):
            self.assertTrue(self.c.can_upgrade_cf_preparation(previous))
            control.atomic_json(directory / "account.json", {"account_id": "f" * 32})
            self.assertFalse(self.c.can_upgrade_cf_preparation(previous))
            (directory / "account.json").unlink()
            self.c.installed_sha = Mock(return_value="c" * 40)
            self.c.resume_pinned_runtime("cf", False)
        self.assertEqual(self.c.op["runtime_sha"], "c" * 40)
        self.assertEqual(self.c.op["source_sha"], SHA)

    def test_update_can_resume_interrupted_browser_callback_before_remote_writes(self):
        self.c.credentials()
        previous = "8ff95725ed64672e0ddd7b65a7dba298f9c7ad06"
        self.c.op.update(source_sha=previous, phase="CF_PREPARE", status="PAUSED",
                         cf_preparation_started=True)
        directory = self.base / "runner" / "operations" / TXN
        directory.mkdir(parents=True)
        control.atomic_json(directory / "plan.json", {"source_sha": previous, "operation_id": TXN})
        (directory / "linux_deploy.private.log").write_text("AARIS_CF_CALLBACK_LOGIN_STARTED\n")
        self.c.installed_sha = Mock(return_value=SHA)
        with patch.dict(os.environ, {"AARIS_CF_RUNNER_STATE": str(self.base / "runner")}):
            self.c.resume_pinned_runtime("cf", False)
            control.atomic_json(directory / "account.json", {"account_id": "f" * 32})
            self.assertTrue(self.c.can_upgrade_cf_preparation(previous))
            control.atomic_json(directory / "phase.json", {"state": "SUBDOMAIN_REGISTER_REQUESTED"})
            self.assertFalse(self.c.can_upgrade_cf_preparation(previous))
        self.assertEqual(self.c.op["id"], TXN)
        self.assertEqual(self.c.op["source_sha"], previous)
        self.assertEqual(self.c.op["runtime_sha"], SHA)

    def test_cf_after_completion_starts_fresh_switch_operation(self):
        self.c.op["status"] = "COMPLETE"
        self.c.config["desired_broker"] = {"broker_url": OLD, "operation": TXN}
        self.c.save()
        self.c.load_operation("cf")
        self.assertNotEqual(self.c.op["id"], TXN)
        self.assertNotIn("candidate", self.c.op)
        self.assertNotIn("cf_account", self.c.op)

    def test_resuming_completed_runner_requires_fresh_authenticated_probe_without_deploy(self):
        self.c.credentials()
        receipt = {"state": "CF_DEPLOYED_DO_PROBE_PENDING", "operation_id": TXN,
                   "source_sha": SHA, "account_id": "f" * 32, "broker_url": NEW}
        control.atomic_json(self.c.base / "operations" / TXN / "cf-candidate.json", receipt)
        self.c.verify_broker_candidate = Mock()
        self.c.runner.run = Mock(side_effect=AssertionError("Runner already completed"))
        self.c.cf_prepare()
        self.c.verify_broker_candidate.assert_called_once_with(receipt)
        self.c.runner.run.assert_not_called()
        self.assertEqual(self.c.op["candidate"], receipt)

    def test_config_read_upgrade_finishes_saved_switch_without_redeploying(self):
        self.c.credentials()
        worker_source = "2c81c2853955ee47a6b26414c7ab0d277665a100"
        previous_runtime = control.CF_CONFIG_READ_RELEASE
        receipt = {"state": "CF_DEPLOYED_DO_PROBE_PENDING", "operation_id": TXN,
                   "source_sha": worker_source, "account_id": "f" * 32, "broker_url": NEW}
        self.c.op.update(source_sha=worker_source, runtime_sha=previous_runtime, status="PAUSED",
                         phase="CF_BROKER_VERIFIED", last_error="CANONICAL_CONFIG_READ_UNCONFIRMED",
                         candidate=receipt)
        with patch.dict(self.c.op, {"commit_requested": True}):
            self.assertFalse(self.c.can_upgrade_cf_config_read(previous_runtime))
        with patch.dict(self.c.op, {"candidate": {**receipt, "source_sha": SHA}}):
            self.assertFalse(self.c.can_upgrade_cf_config_read(previous_runtime))
        self.c.config["active"] = {"broker_url": OLD, "machine": "old-machine"}
        self.c.save()
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.runner.run = Mock(return_value=(0, ""))
        self.c.request_json = Mock(side_effect=lambda _, **options: {
            "nonce": options["data"]["nonce"], "storage_ready": True, "service": "aaris-turbo",
            "transaction_protocol": 1, "source_sha": worker_source, "deployment_operation": TXN,
        })
        self.c.gh = Mock(side_effect=AssertionError("CF must be independent of GitHub"))
        self.c.execute("cf")
        self.assertEqual(self.c.op["status"], "COMPLETE")
        self.assertEqual(self.c.op["source_sha"], worker_source)
        self.assertEqual(self.c.op["runtime_sha"], SHA)
        self.assertEqual(self.c.op["id"], TXN)
        self.assertEqual(self.c.config["active"]["broker_url"], OLD)
        self.assertEqual(self.c.config["desired_broker"]["state"], "CF_READY_CODESPACE_PENDING")
        self.assertEqual(self.c.config["desired_broker"]["broker_url"], NEW)
        self.c.gh.assert_not_called()
        self.c.request_json.assert_called_once()
        self.c.runner.run.assert_called_once()
        self.assertEqual(self.c.runner.run.call_args.args[0][-4:], ["--mode", "commit", "--operation", TXN])

    def test_new_broker_retries_edge_errors_before_accepting_storage_proof(self):
        self.c.credentials()
        receipt = {"state": "CF_DEPLOYED_DO_PROBE_PENDING", "operation_id": TXN,
                   "source_sha": SHA, "account_id": "f" * 32, "broker_url": NEW}
        nonces = []

        def probe(url, **options):
            self.assertEqual(url, NEW + "/broker/check")
            self.assertNotIn("candidate", self.c.op)
            nonces.append(options["data"]["nonce"])
            if len(nonces) < 3:
                raise control.SetupError("BROKER_HTTP_FAILED", http=(401, 404)[len(nonces) - 1])
            return {"nonce": nonces[-1], "storage_ready": True, "service": "aaris-turbo",
                    "transaction_protocol": 1, "source_sha": SHA, "deployment_operation": TXN}

        self.c.request_json = Mock(side_effect=probe)
        with patch.object(control.time, "sleep") as sleep:
            self.c.accept_cf_candidate(receipt)
        self.assertEqual([call.args[0] for call in sleep.call_args_list], [1, 2])
        self.assertEqual(len(set(nonces)), 3)
        self.assertEqual(self.c.op["candidate"], receipt)

    def test_saved_deployment_for_other_source_is_never_accepted(self):
        wrong = {"state": "CF_DEPLOYED_DO_PROBE_PENDING", "operation_id": TXN,
                 "source_sha": "c" * 40, "account_id": "f" * 32, "broker_url": NEW}
        control.atomic_json(self.c.base / "operations" / TXN / "cf-candidate.json", wrong)
        self.c.verify_broker_candidate = Mock()
        with self.assertRaisesRegex(control.SetupError, "CF_PREPARATION_RECEIPT_MISMATCH"):
            self.c.cf_prepare()
        self.c.verify_broker_candidate.assert_not_called()

    def test_login_failure_reports_fixed_reason_without_private_output(self):
        self.c.runner.run = Mock(return_value=(1, "PRIVATE_TEST_SENTINEL\n"
            "AARIS_CF_LOGIN_CODE_EXPIRED\nAARIS_CF_LINUX_DEPLOY_FAILED\n"))
        with self.assertRaisesRegex(control.SetupError, "CF_LOGIN_CODE_EXPIRED") as raised:
            self.c.cf_prepare()
        self.c.reporter.error(raised.exception)
        self.assertIn("failed_step=AARIS_CF_LOGIN_CODE_EXPIRED", self.output.getvalue())
        self.assertNotIn("PRIVATE_TEST_SENTINEL", self.output.getvalue())

    def test_cf_login_reports_http_status_without_including_oauth_link(self):
        url = ("https://dash.cloudflare.com/oauth2/auth?response_type=code"
               "&client_id=54d11594-84e4-41aa-b438-e81b8fa78ee7"
               "&redirect_uri=http%3A%2F%2Flocalhost%3A8976%2Foauth%2Fcallback"
               "&scope=account%3Aread%20offline_access&state=" + "s" * 32
               + "&code_challenge=" + "c" * 43 + "&code_challenge_method=S256")
        self.c.runner_event("AARIS_CF_AUTH_URL=" + url)
        self.assertIn(url, self.output.getvalue())
        self.c.runner.run = Mock(return_value=(1, "AARIS_CF_LOGIN_HTTP_REJECTED\n"
            "AARIS_CF_LOGIN_HTTP_STATUS=403\nAARIS_CF_LINUX_DEPLOY_FAILED\n"))
        with self.assertRaisesRegex(control.SetupError, "CF_LOGIN_HTTP_REJECTED") as failure:
            self.c.cf_prepare()
        self.c.reporter.error(failure.exception)
        box = self.output.getvalue().split("--- COPY FOR CHATGPT ---")[1]
        self.assertIn("http_status=403", box)
        self.assertNotIn("oauth2", box)
        self.assertNotIn("code_challenge", box)

    def test_cf_cli_ctrl_c_keeps_operation_keys_for_same_command(self):
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.op["cf_preparation_started"] = True
        self.c.save()
        private_before = self.c.credentials()
        self.c.do_cf = Mock(side_effect=control.Cancelled(signal.SIGINT))
        self.c.gh = Mock(side_effect=AssertionError("Pause cannot cancel a remote process"))
        with patch.object(control, "Controller", return_value=self.c):
            self.assertEqual(control.main(["cf"]), 130)
        self.assertIn("CF चलाएँ", self.output.getvalue())
        self.assertEqual(self.c.credentials(), private_before)
        resumed = control.Controller(self.c.base, control.Reporter(self.output))
        try:
            resumed.load_operation("cf")
            self.assertEqual(resumed.op["id"], TXN)
            self.assertEqual(resumed.op["status"], "PAUSED")
            self.assertTrue(resumed.op["cf_preparation_started"])
        finally:
            resumed.close()

    def test_network_retry_keeps_saved_github_login_and_skips_another_browser_prompt(self):
        profile = self.base / "github-profile"
        self.c.gh = Mock(return_value=(1, "dial tcp: lookup api.github.com: no such host"))
        self.c.runner.run = Mock()
        with self.assertRaisesRegex(control.SetupError, "GITHUB_LOGIN_NETWORK_RETRY"):
            self.c.auth(profile)
        self.c.runner.run.assert_not_called()

    def test_cd_resume_reuses_the_login_already_cached_for_that_operation(self):
        self.c.op["command"] = "codespace"
        profile = self.c.base / "operations" / TXN / "github-staging"
        profile.mkdir()
        (profile / "hosts.yml").write_text("test-owner-profile")
        self.c.auth = Mock(return_value="hosting-owner")
        self.c.machines = Mock(return_value=[{"name": "exact-machine", "state": "Available"}])
        self.c.select_host()
        self.c.auth.assert_called_once_with(profile, fresh=False)
        self.assertEqual(self.c.op["machine"], "exact-machine")

    def test_interrupted_workflow_discovery_stops_with_receipt_and_never_dispatches_again(self):
        self.c.op.update(dispatch_sent=True, machine="existing-machine")
        self.c.stage_credential = Mock()
        self.c.find_run = Mock(return_value=None)
        self.c.gh = Mock(side_effect=AssertionError("A second workflow would duplicate the transaction"))
        with patch.object(control.time, "sleep") as sleep:
            with self.assertRaisesRegex(control.SetupError, "WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED"):
                self.c.prepare_agent(NEW)
        self.assertEqual(sleep.call_count, 7)
        self.assertTrue(self.c.op["dispatch_sent"])
        self.c.gh.assert_not_called()

    def test_matching_published_broker_is_not_written_again(self):
        self.c.read_broker_variable = Mock(return_value=NEW)
        self.c.gh = Mock()
        self.c.set_broker_variable(NEW, desired=True)
        self.c.gh.assert_not_called()

    def test_first_cf_saves_verified_broker_before_github_sign_in(self):
        self.c.op["candidate"] = {"broker_url": NEW, "account_id": "f" * 32}
        self.c.cf_prepare = Mock()
        self.c.runner.run = Mock(return_value=(0, ""))
        self.c.gh = Mock(side_effect=AssertionError("CF must work before GitHub login"))
        self.c.do_cf()
        self.assertEqual(self.c.config["desired_broker"]["broker_url"], NEW)
        self.assertEqual(self.c.config["desired_broker"]["state"], "CF_READY_CODESPACE_PENDING")
        self.assertEqual(self.c.main_selection(), control.DEFAULT_MAIN)
        self.c.gh.assert_not_called()

    def test_main_selection_keeps_cloudflare_and_host_profiles(self):
        target = control.MainRepository("backup-owner/Game", 765, 456, "project/recovery")
        active = {"broker_url": OLD, "hosting_profile": "keep-this-host", "machine": "active-machine"}
        desired = {"broker_url": NEW, "state": "CF_READY_CODESPACE_PENDING"}
        self.c.config.update(active=active, desired_broker=desired)
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        user = {"id": target.owner_id, "login": target.owner}
        repo = {"full_name": target.repository, "id": target.repository_id,
                "owner": {"id": target.owner_id}, "permissions": {"admin": True}}
        self.c.gh = Mock(side_effect=[(0, json.dumps(user)), (0, json.dumps(repo)), (0, SHA)])
        self.c.execute("main", repository=target.repository, branch=target.branch)
        restored = control.read_json(self.c.config_file)
        self.assertEqual(restored["main_selection"], target.receipt())
        self.assertEqual(restored["active"], active)
        self.assertEqual(restored["desired_broker"], desired)
        profile = self.c.main_profile(target.repository)
        self.assertNotEqual(profile, self.c.master())
        self.assertEqual(self.c.gh.call_count, 3)
        self.c.gh.assert_any_call(["api", "user"], Path(profile), check=False)
        self.c.gh.assert_any_call(["api",
            "repos/backup-owner/Game/contents/ProjectSettings/ProjectVersion.txt?ref=refs%2Fheads%2Fproject%2Frecovery",
            "--jq", ".sha"], profile)

    def test_failed_main_verification_keeps_saved_default(self):
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        self.c.auth = Mock()
        self.c.gh_json = Mock(return_value={
            "full_name": "backup-owner/Game", "id": 765, "owner": {"id": 456},
            "permissions": {"admin": True},
        })
        self.c.github_user = Mock(return_value={"id": 123, "login": "another-user"})
        self.c.gh = Mock()
        with self.assertRaisesRegex(control.SetupError, "CANONICAL_NUMERIC_IDENTITY_MISMATCH"):
            self.c.execute("main", repository="backup-owner/Game", branch="release")
        self.assertEqual(self.c.main_selection(), control.DEFAULT_MAIN)
        self.assertNotIn("main_selection", control.read_json(self.c.config_file))
        self.c.gh.assert_not_called()

    def test_cd_pins_main_branch_and_prompts_for_host_before_setup(self):
        target = control.MainRepository("backup-owner/Game", 765, 456, "release")
        self.c.config.update(main_selection=target.receipt(), desired_broker={"broker_url": NEW})
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        self.c.load_operation("codespace")
        self.c.op["source_sha"] = SHA
        order = []
        self.c.request_json = Mock(return_value={"transaction_protocol": 1})
        def select_host():
            order.append("hosting")
            self.c.op.update(machine="target-machine", hosting_login="hosting-user",
                             hosting_profile=str(self.base / "hosting"))
        self.c.select_host = Mock(side_effect=select_host)
        self.c.ensure_master = Mock(side_effect=lambda: order.append("bootstrap-owner"))
        self.c.remember_broker_variables = Mock(side_effect=lambda: order.append("broker-config"))
        self.c.auth = Mock(side_effect=lambda *args, **kw: order.append("project-owner"))
        self.c.verify_main_access = Mock()
        self.c.latest_sha = Mock(return_value="e" * 40)
        self.c.prepare_agent = Mock(side_effect=lambda broker: order.append("agent-probe"))
        self.c.commit_agent = Mock(side_effect=lambda: order.append("terminal-ready"))
        self.c.publish_connection = Mock()
        self.c.discover_project = Mock(side_effect=lambda: self.c.op.update(project_dir="/workspaces/game"))
        self.c.runner.run = Mock()
        self.c.provision_watch = Mock()
        self.c.do_codespace()
        self.assertEqual(order, ["hosting", "bootstrap-owner", "agent-probe", "terminal-ready",
                                 "broker-config", "project-owner"])
        self.assertEqual(self.c.op["project_target"], target.receipt())
        self.assertEqual(self.c.op["project_sha"], "e" * 40)
        env = self.c.runner.run.call_args.kwargs["env"]
        self.assertEqual(env["AARIS_MAIN_REPOSITORY"], target.repository)
        self.assertEqual(env["AARIS_MAIN_BRANCH"], target.branch)
        self.assertEqual(env["AARIS_MAIN_REPOSITORY_ID"], str(target.repository_id))
        self.assertEqual(env["AARIS_MASTER_AUTH_DIR"], self.c.main_profile(target.repository))

    def test_cd_resume_preserves_terminal_across_configuration_and_project_failures(self):
        self.c.op.update(command="codespace", machine="exact-machine", hosting_login="hosting-user",
                         hosting_profile=str(self.base / "hosting"))
        self.c.config["desired_broker"] = {"broker_url": NEW}
        self.c.save()
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.request_json = Mock(return_value={"transaction_protocol": 1})
        self.c.ensure_master = Mock(return_value=True)
        self.c.ensure_terminal_broker = Mock()
        self.c.verify_terminal_command = Mock()
        self.c.restore_handoff = Mock()
        self.c.prepare_agent = Mock()
        self.c.remote_transaction = Mock(return_value={"transaction_id": TXN, "state": "READY"})
        self.c.remember_broker_variables = Mock(side_effect=control.SetupError("CANONICAL_CONFIG_READ_UNCONFIRMED"))
        self.c.publish_connection = Mock()
        self.c.discover_project = Mock(side_effect=control.SetupError("CANONICAL_PROJECT_SELECTION_REQUIRED"))
        with patch.object(control, "Controller", return_value=self.c), patch.object(control.time, "time", return_value=1234):
            self.assertEqual(control.main(["codespace", "--resume"]), 1)
        self.c.publish_connection.assert_not_called()
        self.c.discover_project.assert_not_called()
        first = self.c.status(remote=False)
        self.assertEqual(first["status"], "PAUSED")
        self.assertFalse(first["committed"])
        self.assertEqual(first["terminal"], {"machine": "exact-machine", "handover_verified": True, "verified_at": 1234})
        log = self.output.getvalue()
        self.assertLess(log.index("Cloudflare terminal तैयार है"), log.index("reason=CANONICAL_CONFIG_READ_UNCONFIRMED"))
        self.assertIn("terminal_handover=VERIFIED", log)

        self.c.remember_broker_variables.side_effect = None
        def publish(broker):
            self.c.op["committed"] = True
            self.c.save()
        self.c.publish_connection.side_effect = publish
        with patch.object(control, "Controller", return_value=self.c):
            self.assertEqual(control.main(["codespace", "--resume"]), 1)
        self.c.prepare_agent.assert_called_once_with(NEW)
        self.c.remote_transaction.assert_called_once_with("commit")
        self.c.request_json.assert_called_once()
        self.c.discover_project.assert_called_once()
        later = self.c.status(remote=False)
        self.assertTrue(later["committed"])
        self.assertEqual(later["terminal"], first["terminal"])
        self.assertIn("reason=CANONICAL_PROJECT_SELECTION_REQUIRED", self.output.getvalue())
        self.assertEqual(self.output.getvalue().count("terminal_handover=VERIFIED"), 2)

    def test_cd_terminal_first_update_keeps_machine_handover_and_pinned_sources(self):
        self.c.op.update(command="codespace", machine="exact-machine", agent_ready=True, dispatch_sent=True,
                         source_sha="583c261603e2a658b0749b0588948687d7621887", status="PAUSED")
        self.c.save()
        original = self.c.op.copy()
        self.c.installed_sha = Mock(return_value="f" * 40)
        with patch.object(control.os, "execv", side_effect=AssertionError("must use compatible installed controller")):
            self.c.resume_pinned_runtime("codespace", resume=True)
        expected = {**original, "runtime_sha": "f" * 40, "cd_runtime_contract": control.CD_RUNTIME_CONTRACT}
        self.assertEqual(self.c.op, expected)
        self.assertEqual(control.read_json(self.c.base / "operations" / TXN / "operation.json"), expected)

    def test_cd_migrates_game_only_commit_by_reviewed_controller_blob(self):
        self.c.op.update(command="codespace", source_sha="d" * 40, project_sha="e" * 40,
                         machine="exact-machine", commit_requested=True, status="PAUSED")
        self.c.save()
        self.c.installed_sha = Mock(return_value="f" * 40)
        self.c.saved_controller_blob = Mock(return_value="11670654d40cda8b0456ce74ab182a25fe3d2bf6")
        with patch.object(control.os, "execv", side_effect=AssertionError("must not downgrade")):
            self.c.resume_pinned_runtime("codespace", True)
        self.assertEqual(self.c.op["runtime_sha"], "f" * 40)
        self.assertEqual(self.c.op["source_sha"], "d" * 40)
        self.assertEqual(self.c.op["project_sha"], "e" * 40)
        self.assertTrue(self.c.op["commit_requested"])

    def test_cd_unknown_runtime_stops_instead_of_executing_obsolete_code(self):
        self.c.op.update(command="codespace", source_sha="d" * 40, status="PAUSED")
        self.c.installed_sha = Mock(return_value="f" * 40)
        self.c.saved_controller_blob = Mock(return_value="0" * 40)
        with patch.object(control.os, "execv", side_effect=AssertionError("must not downgrade")):
            with self.assertRaisesRegex(control.SetupError, "CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED"):
                self.c.resume_pinned_runtime("codespace", True)
        self.assertNotIn("runtime_sha", self.c.op)

    def test_cd_receipt_contract_accepts_next_reviewed_runtime(self):
        self.c.op.update(command="codespace", source_sha="d" * 40, runtime_sha="e" * 40,
                         cd_runtime_contract=control.CD_RUNTIME_CONTRACT)
        self.c.installed_sha = Mock(return_value="f" * 40)
        self.c.saved_controller_blob = Mock(side_effect=AssertionError("known contract"))
        self.c.resume_pinned_runtime("codespace", True)
        self.assertEqual(self.c.op["runtime_sha"], "f" * 40)

    def test_saved_controller_blob_uses_git_object_bytes(self):
        release = self.base / ".local/share/aaris-termux/repos/1476186335/releases" / SHA
        target = release / "Tools/Codespaces/switch_controller.py"
        target.parent.mkdir(parents=True)
        (release / "SOURCE_SHA").write_text(SHA + "\n")
        target.write_bytes(b"abc")
        with patch.object(control.Path, "home", return_value=self.base):
            self.assertEqual(self.c.saved_controller_blob(SHA), "f2ba8f84ab5c1bce84a7b441cb1959cfc7093b7f")

    def test_cd_resume_finishes_pending_selection_then_starts_setup_in_same_call(self):
        self.mock_codespaces_login()
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        self.c.load_codespace_selection({})
        self.c.gh = Mock(return_value=(0, json.dumps([self.codespace_fixture()])))
        self.c.do_codespace = Mock()
        self.c.execute("codespace", resume=True)
        self.c.do_codespace.assert_called_once()
        self.assertEqual(self.c.op["machine"], "exact-machine")
        self.assertEqual(self.c.op["command"], "codespace")
        self.c.auth.assert_called_once()

    def test_cd_new_saved_selection_skips_old_committed_project_monitor(self):
        self.mock_codespaces_login()
        self.c.op.update(command="codespace", committed=True, machine="old-machine", status="PROVISIONING")
        self.c.save()
        self.c.gh = Mock(return_value=(0, json.dumps([self.codespace_fixture()])))
        self.c.execute("codespace")
        self.c.lock.close()
        self.c.do_codespace = Mock()
        self.c.execute("codespace", resume=True)
        self.assertEqual(self.c.op["machine"], "exact-machine")
        self.assertEqual(self.c.config["project_operation"], TXN)
        self.c.do_codespace.assert_called_once()

    def test_new_selection_skips_previous_prepare_only_candidate_even_without_its_grant(self):
        self.mock_codespaces_login()
        self.c.op.update(command="codespace", machine="old-machine", dispatch_sent=True, status="PAUSED")
        self.c.save()
        self.c.gh = Mock(return_value=(0, json.dumps([self.codespace_fixture()])))
        self.c.execute("codespace")
        self.c.lock.close()
        self.c.terminal_transaction = Mock(side_effect=AssertionError("old grant must not be used"))
        self.c.do_codespace = Mock()
        self.c.execute("codespace", resume=True)
        self.assertEqual(self.c.op["machine"], "exact-machine")
        self.c.reconcile_prior_transition()
        self.c.terminal_transaction.assert_not_called()
        archived = control.read_json(self.c.base / "operations" / TXN / "operation.json")
        self.assertTrue(archived["dispatch_sent"])

    def test_cd_new_saved_selection_keeps_uncertain_predecessor(self):
        self.mock_codespaces_login()
        self.c.op.update(command="codespace", machine="old-machine", commit_requested=True, status="PAUSED")
        self.c.save()
        self.c.gh = Mock(return_value=(0, json.dumps([self.codespace_fixture()])))
        self.c.execute("codespace")
        self.c.lock.close()
        self.c.terminal_transaction = Mock(side_effect=control.SetupError("HANDOVER_UNCERTAIN"))
        self.c.do_codespace = Mock()
        self.c.execute("codespace", resume=True)
        self.assertEqual(self.c.op["machine"], "exact-machine")
        self.c.terminal_transaction.assert_not_called()
        self.assertEqual(self.c.op["prior_broker_transitions"], [TXN])
        with self.assertRaisesRegex(control.SetupError, "HANDOVER_UNCERTAIN"):
            self.c.reconcile_prior_transition()
        self.assertEqual(self.c.op["machine"], "exact-machine")
        self.assertEqual(self.c.op["prior_broker_transitions"], [TXN])
        prior = control.read_json(self.c.base / "operations" / TXN / "operation.json")
        self.assertTrue(prior["commit_requested"])
        self.c.terminal_transaction.assert_called_once_with("status")

    def test_pending_cloudflare_preserves_active_connection_and_host_secret(self):
        self.c.config["active"] = {"broker_url": OLD, "machine": "old-machine"}
        variables, secrets = {"AARIS_BROKER_URL": OLD}, {}
        def gh(args, profile=None, **kwargs):
            if args[:2] == ["api", "--include"]:
                return variable_api_response(args, variables)
            if args[:2] == ["variable", "set"]:
                variables[args[2]] = args[-1]
                return 0, ""
            if args[:2] == ["secret", "set"]:
                secrets[args[2]] = kwargs.get("data")
            return 0, ""
        self.c.gh = gh
        self.c.runner.run = Mock(return_value=(0, ""))
        self.c.publish_connection(NEW, pending=True)
        self.assertEqual(variables["AARIS_BROKER_URL"], OLD)
        self.assertEqual(variables["AARIS_NEXT_BROKER_URL"], NEW)
        self.assertEqual(self.c.config["active"]["machine"], "old-machine")
        self.assertEqual(self.c.config["desired_broker"]["state"], "CF_READY_CODESPACE_PENDING")
        self.assertNotIn("CODESPACE_PAT", secrets)
        self.assertTrue(self.c.op["committed"])

    def test_first_cd_without_cloudflare_does_not_block_following_ccf(self):
        self.c.op["status"] = "CANCELLED"
        self.c.save()
        self.c.load_operation("codespace")
        first_cd = self.c.op["id"]
        self.c.read_broker_variable = Mock(return_value="")
        self.c.select_host = Mock()
        self.c.prepare_agent = Mock()
        with self.assertRaisesRegex(control.SetupError, "RUN_CCF_ONCE_TO_SAVE_CLOUDFLARE"):
            self.c.do_codespace()
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.c.select_host.assert_not_called()
        self.c.prepare_agent.assert_not_called()
        self.c.close()
        self.c = control.Controller(self.base / "config", control.Reporter(self.output))
        self.c.load_operation("cf")
        self.assertEqual(self.c.op["command"], "cf")
        self.assertNotEqual(self.c.op["id"], first_cd)

    def test_missing_broker_does_not_discard_an_existing_remote_transaction(self):
        self.c.op.update(command="codespace", dispatch_sent=True, machine="existing-machine")
        self.c.read_broker_variable = Mock(return_value="")
        with self.assertRaisesRegex(control.SetupError, "SAVED_BROKER_IDENTITY_MISSING_RECONCILE_REQUIRED"):
            self.c.do_codespace()
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.assertTrue(self.c.op["dispatch_sent"])

    def test_probe_from_other_deployment_does_not_change_active(self):
        self.c.config["active"] = {"broker_url": OLD}
        self.c.credentials()
        self.c.request_json = lambda url, **kw: {
            "nonce": kw["data"]["nonce"], "storage_ready": True, "service": "aaris-turbo",
            "transaction_protocol": 1, "source_sha": SHA, "deployment_operation": "d" * 32}
        with self.assertRaisesRegex(control.SetupError, "CF_DURABLE_OBJECT_PROBE_FAILED"):
            self.c.verify_broker_candidate({"broker_url": NEW})
        self.assertEqual(self.c.config["active"]["broker_url"], OLD)
        self.assertFalse(self.c.op["committed"])

    def test_failed_current_broker_read_does_not_authorize_overwrite(self):
        for reply, http in (
            ((1, "network unavailable, HTTP 404 is not a real response"), 0),
            ((1, "HTTP/2.0 403 Forbidden\nContent-Type: application/json\r\n\r\n{}"), 403),
            ((0, "HTTP/2.0 200 OK\nContent-Type: application/json\r\n\r\n{}"), 200),
        ):
            with self.subTest(http=http):
                self.c.gh = Mock(return_value=reply)
                with self.assertRaisesRegex(control.SetupError, "CANONICAL_CONFIG_READ_UNCONFIRMED") as failure:
                    self.c.set_broker_variable(NEW)
                self.assertEqual(failure.exception.http, http)
                self.c.gh.assert_called_once()
                self.assertEqual(self.c.gh.call_args.args[0][:2], ["api", "--include"])

    def test_unknown_cloudflare_abort_preserves_probe_key_and_operation(self):
        self.c.op["cf_preparation_started"] = True
        credentials = self.c.credentials()
        self.c.runner.run = Mock(return_value=(76, "AARIS_CF_ABORT_REQUIRES_REMOTE_RECONCILIATION"))
        self.c.cancel()
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.assertEqual(control.read_json(self.c.secrets_file()), credentials)
        self.assertNotIn("CANCELLED", self.output.getvalue())

    def test_cancel_before_dispatch_removes_only_owned_staging(self):
        self.c.op["cf_preparation_started"] = True
        self.c.credentials()
        owned = self.c.base / "operations" / TXN / "github-staging"
        owned.mkdir()
        (owned / "hosts.yml").write_text("private")
        old = self.c.base / "codespace-gh"
        old.mkdir()
        (old / "hosts.yml").write_text("keep")
        self.c.runner.run = Mock(return_value=(0, ""))
        self.c.cancel()
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertFalse(owned.exists())
        self.assertFalse(self.c.secrets_file().exists())
        self.assertEqual((old / "hosts.yml").read_text(), "keep")

    def test_cancel_after_commit_does_not_revert_or_cancel_remote(self):
        self.c.op["committed"] = True
        self.c.gh = Mock(side_effect=AssertionError("No remote mutation after committed monitor cancellation"))
        self.c.cancel()
        self.assertTrue(self.c.op["committed"])
        self.assertNotEqual(self.c.op["status"], "CANCELLED")

    def test_commit_uncertainty_keeps_receipt_for_reconciliation(self):
        self.c.op["commit_requested"] = True
        credentials = self.c.credentials()
        self.c.cancel()
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.assertEqual(control.read_json(self.c.secrets_file()), credentials)

    def test_real_commit_markers_are_followed_by_authoritative_json_status(self):
        self.c.op["machine"] = "exact-codespace"
        called = []
        def gh(args, *rest, **kwargs):
            called.append(args)
            return 0, "TURBO_TRANSACTION_READY\n" + json.dumps({"transaction_id": TXN, "state": "READY"})
        self.c.gh = gh
        result = self.c.remote_transaction("commit")
        self.assertEqual(result["state"], "READY")
        self.assertIn("--commit", called[0][-1])
        self.assertIn("--status", called[0][-1])
        self.assertIn(TXN, called[0][-1])
        self.assertIn("pwd.getpwuid", called[0][-1])
        self.assertEqual(called[0][3], "exact-codespace")

    def test_other_transaction_ready_is_not_accepted(self):
        self.c.op["machine"] = "exact-codespace"
        self.c.gh = Mock(return_value=(0, json.dumps({"transaction_id": "d" * 32, "state": "READY"})))
        with self.assertRaises(control.SetupError):
            self.c.remote_transaction("status")

    def test_reconcile_required_does_not_poll_forever(self):
        self.c.remote_transaction = Mock(return_value={"transaction_id": TXN, "state": "RECONCILE_REQUIRED"})
        with patch.object(control.time, "sleep", side_effect=AssertionError("must not poll terminal state")):
            with self.assertRaisesRegex(control.SetupError, "AGENT_HANDOVER_NOT_COMMITTED"):
                self.c.commit_agent()

    def test_cd_resume_reads_ready_receipt_without_repeating_commit(self):
        self.c.op.update(command="codespace", commit_requested=True, machine="exact-machine")
        self.c.remote_transaction = Mock(return_value={"transaction_id": TXN, "state": "READY"})
        self.c.commit_agent()
        self.c.remote_transaction.assert_called_once_with("status")
        self.assertTrue(self.c.op["agent_ready"])

    def test_cd_resume_retires_only_authenticated_aborted_predecessor(self):
        self.c.op.update(command="codespace", commit_requested=True, machine="exact-machine")
        self.c.remote_transaction = Mock(side_effect=[
            {"transaction_id": TXN, "state": "RECONCILE_REQUIRED", "error": "PROTOCOLCONFLICT"},
            {"transaction_id": TXN, "state": "ABORTED", "abort_verified": True},
        ])
        with self.assertRaisesRegex(control.SetupError, "AGENT_HANDOVER_ABORTED_RETRY_SAFE"):
            self.c.commit_agent()
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.op["handover_state"], "ABORTED")
        self.assertEqual([x.args[0] for x in self.c.remote_transaction.call_args_list], ["status", "inspect-abort"])

    def test_cd_resume_preserves_ambiguous_receipt_and_reports_actual_phase(self):
        self.c.op.update(command="codespace", commit_requested=True, machine="exact-machine")
        self.c.remote_transaction = Mock(side_effect=[
            {"transaction_id": TXN, "state": "RECONCILE_REQUIRED", "error": "ACTIVE_CONFIGURATION_CHANGED"},
            {"transaction_id": TXN, "state": "RECONCILE_REQUIRED", "abort_verified": False},
        ])
        with self.assertRaisesRegex(control.SetupError, "AGENT_HANDOVER_NOT_COMMITTED_RECONCILE_REQUIRED_ACTIVE_CONFIGURATION_CHANGED"):
            self.c.commit_agent()
        self.assertEqual(self.c.op["status"], "RECONCILE_REQUIRED")
        self.assertEqual(self.c.op["phase"], "AGENT_COMMIT_RECONCILE")
        self.assertEqual(self.c.reporter.step, "AGENT_COMMIT_RECONCILE")
        self.assertEqual([x.args[0] for x in self.c.remote_transaction.call_args_list], ["status", "inspect-abort"])

    def test_cd_resume_restarts_only_same_inflight_transaction(self):
        self.c.op.update(command="codespace", commit_requested=True, machine="exact-machine")
        self.c.remote_transaction = Mock(side_effect=[
            {"transaction_id": TXN, "state": "DRAINING"},
            {"transaction_id": TXN, "state": "READY"},
        ])
        self.c.commit_agent()
        self.assertEqual([x.args[0] for x in self.c.remote_transaction.call_args_list], ["status", "resume"])
        self.assertTrue(self.c.op["agent_ready"])

    def test_cd_recovers_previous_offline_claims_and_commits_same_transaction(self):
        old_machine, old_id = "old-machine", "d" * 32
        self.c.op.update(command="codespace", machine="selected-machine", commit_requested=True,
                         hosting_user_id=7, hosting_profile="candidate-profile", broker_url=NEW)
        self.c.credentials()
        folder = control.private_dir(self.c.base / "operations" / old_id)
        control.atomic_json(folder / "credentials.json", {"agent_token":"1"*64})
        control.atomic_json(folder / "operation.json", {"machine":old_machine, "id":old_id, "broker_url":NEW,
                            "committed":True, "hosting_user_id":7, "hosting_profile":"old-profile"})
        self.c.config["active"] = {"machine":old_machine, "operation":old_id, "broker_url":NEW}
        self.c.github_user = Mock(return_value={"id":7})
        self.c.gh = Mock(return_value=(0,'HTTP/2.0 200 OK\n\n{"name":"old-machine","owner":{"id":7},"state":"Shutdown"}'))
        claims = [{"id":"stale-1","started_at":1},{"id":"stale-2","started_at":2}]
        self.c.request_json = Mock(side_effect=[
            {"transaction_id":TXN, "machine":"selected-machine", "state":"draining", "selected":False,
             "expired_running_jobs":2, "drain_source":{"machine":old_machine,"generation":1,"transaction_id":old_id}},
            {"ok":True,"transaction_id":TXN,"generation":1,"claims":claims}, {"ok":True}])
        self.c.remote_transaction = Mock(side_effect=[
            {"state":"RECONCILE_REQUIRED","error":"JOB_COMPLETION_UNCONFIRMED"},
            {"state":"RECONCILE_REQUIRED","abort_verified":False},
            {"state":"DRAINING","drain_verified":True},{"state":"READY"}])
        self.c.commit_agent()
        self.assertTrue(self.c.op["agent_ready"])
        self.assertEqual([x.args[0] for x in self.c.remote_transaction.call_args_list],
                         ["status","inspect-abort","recheck-drain","resume"])
        call = self.c.request_json.call_args_list[-1]
        self.assertEqual(call.args[0], NEW+"/agent/old-machine/control")
        self.assertEqual(call.kwargs["bearer"], "1"*64)
        self.assertEqual(call.kwargs["data"], {"operation":"settle-offline-drain","claims":claims,
                         "provider_state":"Shutdown","transaction_id":TXN,"generation":1})

    def test_old_host_absence_requires_full_owner_inventory_and_original_repo_access(self):
        self.c.op["hosting_user_id"] = 7
        self.c.github_user = Mock(return_value={"id":7})
        previous = {"id":TXN,"hosting_user_id":7,"hosting_profile":"old-profile"}
        control.atomic_json(self.c.selection_path(TXN),{"machine":"old-machine","hosting_user_id":7,
                            "machine_repository":control.CANONICAL})
        for scopes, total, expected in [("repo,codespace",0,"Deleted"),("repo",0,"SCOPE"),
                                       ("repo,codespace",1,"INVENTORY")]:
            self.c.gh = Mock(side_effect=[(1,"HTTP/2.0 404 Not Found\n\n{}"),
                                         (0,"HTTP/2.0 200 OK\nX-OAuth-Scopes: "+scopes+"\n\n{}")])
            self.c.gh_json = Mock(side_effect=[{"full_name":control.CANONICAL},
                                  [{"total_count":total,"codespaces":[]}]])
            if expected=="Deleted":
                self.assertEqual(self.c.offline_host_state("old-machine",previous),expected)
            else:
                with self.assertRaisesRegex(control.SetupError, expected):
                    self.c.offline_host_state("old-machine",previous)
        for state in ("Available","ShuttingDown","Unknown"):
            info={"name":"old-machine","owner":{"id":7},"state":state}
            self.c.gh=Mock(return_value=(0,"HTTP/2.0 200 OK\n\n"+json.dumps(info)))
            with self.assertRaisesRegex(control.SetupError,"STILL_ACTIVE_OR_TRANSITIONING"):
                self.c.offline_host_state("old-machine",previous)

    def test_previous_host_reauth_isolated_after_github_rejects_credentials(self):
        previous={"id":"d"*32,"hosting_user_id":7,"hosting_profile":"old-profile","hosting_login":"old-owner"}
        self.c.github_user=Mock(return_value={})
        recovery=self.c.base/"operations"/TXN/"previous-host-gh"
        self.c.auth=Mock(return_value="old-owner")
        self.c.verified_users[str(recovery)]={"id":7}
        self.c.gh=Mock(return_value=(1,"HTTP/2.0 503 Unavailable\n\n{}"))
        with self.assertRaisesRegex(control.SetupError,"PREVIOUS_HOST_GITHUB_READ_UNCONFIRMED"):
            self.c.offline_host_state("old-machine",previous)
        self.c.auth.assert_not_called()
        self.c.gh=Mock(side_effect=[(1,"gh: Bad credentials (HTTP 401)"),
                       (0,'HTTP/2.0 200 OK\n\n{"name":"old-machine","owner":{"id":7},"state":"Shutdown"}')])
        self.assertEqual(self.c.offline_host_state("old-machine",previous),"Shutdown")
        self.c.auth.assert_called_once_with(recovery,fresh=True,automatic_browser=True)

    def test_missing_wrong_and_rejected_host_logins_can_be_recovered(self):
        for rc, raw in [
                (4, "To get started with GitHub CLI, please run: gh auth login"),
                (1, "gh: Bad credentials (HTTP 401)"),
                (1, "gh: Forbidden (HTTP 403)"),
                (1, "warning from CLI\nHTTP/2.0 401 Unauthorized\n\n{}"),
                (0, 'HTTP/2.0 200 OK\r\n\r\n{"id":8}')]:
            with self.subTest(rc=rc, raw=raw):
                self.c.gh = Mock(return_value=(rc,raw))
                self.assertTrue(self.c.previous_host_login_needed("profile",7))
        self.c.gh = Mock(return_value=(0,'notice\nHTTP/2.0 200 OK\r\nFoo: abc\r\n\r\n{"id":7}'))
        self.assertFalse(self.c.previous_host_login_needed("profile",7))

    def test_previous_host_reports_restrictions_and_keeps_http_status(self):
        for status, detail, code in [
                (403,"API rate limit exceeded","RATE_LIMITED"),
                (403,"Your account was suspended.","ACCOUNT_RESTRICTED"),
                (429,"","RATE_LIMITED"),(503,"","READ_UNCONFIRMED")]:
            with self.subTest(status=status, detail=detail):
                self.c.gh = Mock(return_value=(1,f"gh: {detail} (HTTP {status})"))
                with self.assertRaisesRegex(control.SetupError, code) as failure:
                    self.c.previous_host_login_needed("profile",7)
                self.assertEqual(failure.exception.http,status)

    def test_previous_host_reuses_verified_login_from_an_older_selection(self):
        ident="c"*32
        path=self.c.selection_path(ident)
        profile=path.parent/"github-staging"
        profile.mkdir(parents=True)
        (profile/"hosts.yml").touch()
        control.atomic_json(path,{"id":ident,"canonical":control.CANONICAL,"hosting_user_id":7})
        self.c.github_user=Mock(side_effect=[{"id":8},{"id":7}])
        self.c.auth=Mock(side_effect=AssertionError("unexpected device login"))
        self.assertEqual(self.c.previous_host_profile({"hosting_profile":"expired","hosting_user_id":7}),profile)
        self.c.auth.assert_not_called()

    def test_reopen_legacy_journal_requires_unchanged_pointer_and_empty_drain(self):
        import transaction_install as install
        import contextlib
        machine="selected-machine"
        layout=install.Layout(self.base/"virtual-home")
        directory=control.private_dir(layout.transaction(TXN))
        candidate=control.private_dir(layout.generations/TXN)
        self.c.op["machine"]=machine
        install.request_action(directory,"commit")
        local=dict(transaction_id=TXN,machine=machine,state="RECONCILE_REQUIRED",
                   error="JOB_COMPLETION_UNCONFIRMED",candidate=str(candidate),
                   previous_fingerprint=layout.fingerprint(),generation=1)
        backend=dict(transaction_id=TXN,machine=machine,state="draining",selected=False,
                     generation=1,active_generation=0,probe_verified=True,running_jobs=0,expired_running_jobs=0)
        bridge=Mock()
        module=dict(vars(install),Layout=lambda:layout,agent_module=lambda path:None,bridge_for=lambda *args:bridge)
        def ssh(args,*unused,**kwargs):
            output=io.StringIO()
            with patch("runpy.run_path",return_value=module),contextlib.redirect_stdout(output):
                exec(compile(shlex.split(args[-1])[2],"<remote-recheck>","exec"),{})
            return 0,output.getvalue()
        self.c.gh=ssh
        for changed, reported, expected in [
                ({"previous_fingerprint":"other"},{},False),({},{"generation":2},False),
                ({},{"selected":True},False),({},{"running_jobs":1},False),({},{"expired_running_jobs":1},False),
                ({},{"probe_verified":False},False),({"error":"PROTOCOLCONFLICT"},{},False),({},{},True)]:
            install.atomic_json(directory/"state.json",dict(local,**changed))
            bridge.transaction.return_value=dict(backend,**reported)
            proof=self.c.remote_transaction("recheck-drain")
            self.assertEqual(proof.get("drain_verified",False),expected)
            self.assertEqual(install.state(layout,TXN)["state"],"DRAINING" if expected else "RECONCILE_REQUIRED")

    def test_abort_inspection_does_not_send_commit_abort_or_rollback(self):
        self.c.op["machine"] = "exact-machine"
        calls = []
        def gh(args, *rest, **kwargs):
            calls.append(args)
            return 0, json.dumps({"transaction_id": TXN, "state": "ABORTED", "abort_verified": True})
        self.c.gh = gh
        self.assertTrue(self.c.remote_transaction("inspect-abort")["abort_verified"])
        self.assertEqual(len(calls), 1)
        command = calls[0][-1]
        self.assertNotIn("--commit", command)
        self.assertNotIn("--abort", command)
        self.assertNotIn("--rollback", command)
        import shlex
        compile(shlex.split(command)[2], "<remote-abort-inspection>", "exec")

    def test_exact_workflow_identity_not_latest_run(self):
        self.c.gh_json = Mock(return_value=[
            {"databaseId": 1, "displayTitle": "Aaris switch " + "f" * 32},
            {"databaseId": 2, "displayTitle": "Aaris switch " + TXN},
        ])
        self.assertEqual(self.c.find_run()["databaseId"], 2)

    def test_provider_failure_survives_without_raw_logs_or_false_missing_machine(self):
        logs = "runner step 2026-11-28 TURBO_PROVIDER_REQUEST_REJECTED\nrunner step TURBO_HTTP_STATUS=403\nprivate ghp_supersecret\nTURBO_SECRETACCESSTOKEN\n"
        result = self.c.workflow_failure(logs)
        self.assertEqual((result.code, result.http), ("TURBO_PROVIDER_REQUEST_REJECTED", 403))
        self.c.reporter.error(result)
        self.assertNotIn("ghp_supersecret", self.output.getvalue())
        self.assertNotIn("SECRETACCESSTOKEN", self.output.getvalue())

    def test_failed_optional_cleanup_is_queued_and_retried(self):
        self.c.op.update(committed=True, credential_staged=True, credential_secret="AARIS_STAGE_" + TXN.upper())
        self.c.gh = Mock(return_value=(1, "network unavailable"))
        self.c.cleanup_secret()
        self.c.retry_cleanup()
        self.assertEqual(len(self.c.config["cleanup"]), 1)
        self.assertTrue(self.c.op["committed"])
        self.c.gh = Mock(return_value=(0, ""))
        self.c.retry_cleanup()
        self.assertEqual(self.c.config["cleanup"], [])
        self.assertNotIn("❌", self.output.getvalue())

    def test_runtime_and_project_sources_are_distinct_immutable_values(self):
        commands = []
        def gh(args, *rest, **kwargs):
            commands.append(args[-1])
            return 0, json.dumps({"operation": TXN, "source_sha": "c" * 40, "phase": "STARTING"})
        self.c.gh = gh
        self.c.op["machine"] = "exact-codespace"
        self.c.op["project_dir"] = "/workspaces/Unity-Game-Aris"
        self.c.provision("start")
        self.assertIn("--source-sha", commands[0])
        self.assertIn("c" * 40, commands[0])
        self.assertNotIn(SHA, commands[0])
        self.assertIn("/workspaces/Unity-Game-Aris", commands[0])

    def provision_helper_fixture(self):
        names = ("auto_provision_codespace.sh", "provision_codespace.py", "main_repository.py",
                 "install_unity.sh", "verify_lfs.py", "unity_gui_deps.sh")
        home = self.base / "remote-home"
        home.mkdir()
        legacy = home / ".local/share/aaris-provision" / TXN
        legacy.mkdir(parents=True)
        source = self.base / "helper-source"
        source.mkdir()
        for name in names:
            (legacy / name).write_text("preserved legacy " + name + "\n")
            (legacy / name).chmod(0o700)
            (source / name).write_text("reviewed helper " + name + "\n")
        self.c.op.update(command="codespace", machine="exact-codespace",
                         project_dir="/workspaces/Unity-Game-Aris")
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.save()
        def gh(args, *rest, **options):
            command = shlex.split(args[-1])
            self.assertEqual(command[:2], ["python3", "-c"])
            output = io.StringIO()
            with patch("pwd.getpwuid", return_value=types.SimpleNamespace(pw_dir=str(home))), \
                    patch.object(sys, "stdin", types.SimpleNamespace(buffer=io.BytesIO(options.get("data", b"")))), \
                    patch.object(sys, "stdout", output):
                try:
                    exec(compile(command[2], "<remote-helper-fixture>", "exec"), {})
                except SystemExit as error:
                    if error.code not in (None, 0):
                        raise control.SetupError(str(error.code)) from None
            return 0, output.getvalue()
        self.c.gh = gh
        return home, legacy, source, names

    def test_versioned_provision_helpers_preserve_legacy_and_previous_release(self):
        _, legacy, source, names = self.provision_helper_fixture()
        original = {name: ((legacy / name).read_bytes(), (legacy / name).stat().st_mode) for name in names}
        with patch.object(control, "ROOT", source):
            self.c.install_provision()
            first = legacy / "releases" / SHA
            first_files = {name: ((first / name).read_bytes(), (first / name).stat().st_ino) for name in names}
            self.c.install_provision()  # Same bytes are verified, never replaced.
            self.assertEqual(first_files, {name: ((first / name).read_bytes(), (first / name).stat().st_ino) for name in names})
            newer = "d" * 40
            (source / "provision_codespace.py").write_text("reviewed hook-preserving helper\n")
            self.c.installed_sha.return_value = newer
            self.c.install_provision()
        self.assertEqual(original, {name: ((legacy / name).read_bytes(), (legacy / name).stat().st_mode) for name in names})
        self.assertEqual(first_files, {name: ((first / name).read_bytes(), (first / name).stat().st_ino) for name in names})
        self.assertEqual((legacy / "releases" / newer / "provision_codespace.py").read_bytes(),
                         (source / "provision_codespace.py").read_bytes())
        saved = control.read_json(self.c.base / "operations" / TXN / "operation.json")
        self.assertEqual(saved["provision_runtime_sha"], newer)
        self.assertTrue(saved["provision_installed"])
        self.assertEqual((saved["id"], saved["source_sha"], saved["project_sha"], saved["machine"]),
                         (TXN, SHA, "c" * 40, "exact-codespace"))

    def test_conflicting_version_does_not_replace_bytes_or_publish_selector(self):
        _, legacy, source, _ = self.provision_helper_fixture()
        with patch.object(control, "ROOT", source):
            self.c.install_provision()
            before = (self.c.base / "operations" / TXN / "operation.json").read_bytes()
            newer = "d" * 40
            conflict = legacy / "releases" / newer / "provision_codespace.py"
            conflict.parent.mkdir()
            conflict.write_bytes(b"unknown existing helper")
            self.c.installed_sha.return_value = newer
            with self.assertRaisesRegex(control.SetupError, "PROVISION_HELPER_SOURCE_CHANGED"):
                self.c.install_provision()
        self.assertEqual(conflict.read_bytes(), b"unknown existing helper")
        self.assertEqual(self.c.op["provision_runtime_sha"], SHA)
        self.assertEqual((self.c.base / "operations" / TXN / "operation.json").read_bytes(), before)

    def test_lost_install_response_retains_selector_and_retry_verifies_same_bytes(self):
        _, legacy, source, _ = self.provision_helper_fixture()
        actual_gh = self.c.gh
        def lost_reply(*args, **options):
            actual_gh(*args, **options)
            raise control.SetupError("SSH_RESPONSE_UNKNOWN")
        with patch.object(control, "ROOT", source):
            self.c.gh = lost_reply
            with self.assertRaisesRegex(control.SetupError, "SSH_RESPONSE_UNKNOWN"):
                self.c.install_provision()
            self.assertNotIn("provision_runtime_sha", self.c.op)
            installed = legacy / "releases" / SHA / "provision_codespace.py"
            inode = installed.stat().st_ino
            self.c.gh = actual_gh
            self.c.install_provision()
        self.assertEqual(installed.stat().st_ino, inode)
        self.assertEqual(self.c.op["provision_runtime_sha"], SHA)

    def test_install_requires_verified_marker_before_publishing_selector(self):
        _, _, source, _ = self.provision_helper_fixture()
        self.c.gh = Mock(return_value=(0, "unrelated successful command\n"))
        with patch.object(control, "ROOT", source), \
                self.assertRaisesRegex(control.SetupError, "PROVISION_HELPER_INSTALL_UNCONFIRMED"):
            self.c.install_provision()
        self.assertNotIn("provision_runtime_sha", self.c.op)
        self.assertNotIn("provision_installed", self.c.op)

    def test_helper_install_refuses_redirected_release_parent(self):
        _, legacy, source, _ = self.provision_helper_fixture()
        outside = self.base / "unrelated"
        outside.mkdir()
        (outside / "owner-note").write_text("keep")
        (legacy / "releases").symlink_to(outside, target_is_directory=True)
        with patch.object(control, "ROOT", source), \
                self.assertRaisesRegex(control.SetupError, "UNSAFE_PROVISION_HELPER_PATH"):
            self.c.install_provision()
        self.assertEqual(list(outside.iterdir()), [outside / "owner-note"])
        self.assertEqual((outside / "owner-note").read_text(), "keep")
        self.assertNotIn("provision_runtime_sha", self.c.op)

    def test_helper_install_refuses_special_file_without_reading_it(self):
        _, legacy, source, _ = self.provision_helper_fixture()
        version = legacy / "releases" / SHA
        version.mkdir(parents=True)
        fifo = version / "auto_provision_codespace.sh"
        os.mkfifo(fifo, 0o600)
        with patch.object(control, "ROOT", source), \
                self.assertRaisesRegex(control.SetupError, "UNSAFE_PROVISION_HELPER_PATH"):
            self.c.install_provision()
        self.assertNotIn("provision_runtime_sha", self.c.op)

    def test_provision_launches_selected_version_and_preserves_legacy_fallback(self):
        _, legacy, source, _ = self.provision_helper_fixture()
        calls = []
        def launch(argv):
            calls.append(argv)
            print(json.dumps({"operation": TXN, "source_sha": "c" * 40, "phase": "STARTING"}))
            return 0
        with patch.object(subprocess, "call", side_effect=launch):
            self.c.provision("status")
            with patch.object(control, "ROOT", source):
                self.c.install_provision()
            self.c.provision("start")
            self.c.provision("status")
        self.assertEqual(calls[0][:3], ["bash", str(legacy / "auto_provision_codespace.sh"), "status"])
        for argv, mode in zip(calls[1:], ("start", "status")):
            self.assertEqual(argv[:3], ["bash", str(legacy / "releases" / SHA / "auto_provision_codespace.sh"), mode])
            self.assertEqual(argv[argv.index("--operation") + 1], TXN)
            self.assertEqual(argv[argv.index("--source-sha") + 1], "c" * 40)
            self.assertEqual(argv[argv.index("--project") + 1], "/workspaces/Unity-Game-Aris")

    def test_invalid_provision_selector_is_refused_before_remote_work(self):
        self.c.op.update(machine="exact-codespace", project_dir="/workspaces/Unity-Game-Aris")
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.gh = Mock(side_effect=AssertionError("Invalid selector must not reach SSH"))
        for value in (None, "", "../other-operation", "f" * 39, 10 ** 39):
            with self.subTest(value=value):
                self.c.op["provision_runtime_sha"] = value
                for method in (self.c.validate_operation, self.c.install_provision, lambda: self.c.provision("status")):
                    with self.assertRaisesRegex(control.SetupError, "OPERATION_PROVISION_RUNTIME_SHA_INVALID"):
                        method()
        self.c.op.pop("provision_runtime_sha")
        self.c.op["id"] = "../other-operation"
        with self.assertRaisesRegex(control.SetupError, "OPERATION_IDENTITY_INVALID"):
            self.c.provision("status")
        self.c.gh.assert_not_called()

    def test_new_repository_state_leaves_old_profile_and_pending_operation_untouched(self):
        old = self.base / ".config/aaris-ai/control.json"
        old.parent.mkdir(parents=True)
        original = b'{"canonical":"sundamunda289-art/Unity-Game-Aris","operation":"old-pending"}'
        old.write_bytes(original)
        with patch.object(Path, "home", return_value=self.base):
            other = control.Controller(reporter=control.Reporter(self.output))
            try:
                self.assertEqual(other.base, old.parent / "repos/1476186335")
                self.assertEqual(other.config["canonical"], control.CANONICAL)
                self.assertNotIn("operation", other.config)
                other.save()
                self.assertEqual(old.read_bytes(), original)
                legacy_lock = control.Lock(old.parent / "switch.lock")
                try:
                    self.assertTrue(legacy_lock.acquire())
                    self.assertFalse(other.lock.acquire())
                finally:
                    legacy_lock.close()
            finally:
                other.close()

    def test_recycled_repository_name_is_rejected_before_saving_master_profile(self):
        self.c.auth = Mock()
        self.c.config["master_profile"] = str(self.c.base / "master-gh")
        Path(self.c.config["master_profile"]).mkdir()
        self.c.gh_json = Mock(return_value={"id": 42, "full_name": control.CANONICAL,
            "owner": {"id": control.OWNER_ID}, "permissions": {"admin": True}})
        self.c.github_user = Mock(return_value={"id": control.OWNER_ID, "login": control.DEFAULT_MAIN.owner})
        with self.assertRaisesRegex(control.SetupError,"CANONICAL_NUMERIC_IDENTITY_MISMATCH"):
            self.c.ensure_master()

    def recovery_fixture(self):
        machine = "exact-machine"
        hostname = "hosting-user"
        selection = {"id": "e" * 32, "machine": machine, "machine_id": 98, "machine_repository": control.CANONICAL,
                     "hosting_login": hostname, "hosting_profile": str(self.base / "host"), "hosting_user_id": 17}
        info = {"id": 98, "name": machine, "state": "Available", "owner": {"id": 17, "login": hostname},
                "repository": {"id": control.REPOSITORY_ID, "full_name": control.CANONICAL},
                "devcontainer_path": control.MINIMAL_DEVCONTAINER}
        self.c.op.update(command="codespace", machine=machine, hosting_user_id=17, hosting_login=hostname,
                         hosting_profile=selection["hosting_profile"], project_dir="/workspaces/game",
                         broker_url=NEW, agent_ready=True, committed=True)
        self.c.config["active"] = {"machine": machine, "broker_url": NEW}
        self.c.container = {"kind": "recovery", "config": control.MINIMAL_DEVCONTAINER_BLOB,
                            "startup": SHA, "episode": "9" * 64}
        self.c.gh_json = Mock(return_value=info)
        self.c.save()
        return selection, info

    def test_container_probe_distinguishes_current_os_from_historical_recovery_logs(self):
        from container_probe import container_facts
        release = self.base / "os-release"
        log = self.base / "creation.log"
        log.write_text("2026-12-03 14:35:07.962Z: Creating recovery container.\n")
        release.write_text("ID='ubuntu'\nVERSION_ID=22.04\n")
        self.assertEqual(container_facts(self.base, release, log), {"kind": "ubuntu"})
        release.write_text("ID=debian\nVERSION_ID=12\n")
        self.assertEqual(container_facts(self.base, release, log), {"kind": "unsupported"})
        release.write_text("ID=alpine\n")
        initial = container_facts(self.base, release, log)
        self.assertEqual(initial["kind"], "recovery")
        self.assertNotIn("config", initial)
        log.write_text("2026-12-03 15:00:00.104Z: Creating recovery container.\n")
        self.assertNotEqual(initial["episode"], container_facts(self.base, release, log)["episode"])
        log.unlink()
        self.assertEqual(container_facts(self.base, release, log), {"kind": "unsupported"})

    def test_rebuild_checks_machine_and_startup_before_consent(self):
        selection, info = self.recovery_fixture()
        self.c.gh = Mock(return_value=(0, SHA))
        with patch("builtins.input", side_effect=AssertionError("unexpected prompt")):
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_REVIEW"):
                self.c.repair_container(dict(selection, machine_id=45))
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_REVIEW"):
                self.c.repair_container(dict(selection, machine="different-machine"))
            info["devcontainer_path"] = ".devcontainer/devcontainer.json"
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_REVIEW"):
                self.c.repair_container(selection)
            info["devcontainer_path"] = control.MINIMAL_DEVCONTAINER
            self.c.container["startup"] = "0" * 40
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_REVIEW"):
                self.c.repair_container(selection)
        self.assertTrue(self.c.op["agent_ready"])
        self.assertNotIn("container_rebuild", self.c.op)

    def test_declining_rebuild_leaves_work_and_handover_in_place(self):
        selection, _ = self.recovery_fixture()
        self.c.gh = Mock(return_value=(0, SHA))
        with patch.object(sys.stdin, "isatty", return_value=True), patch("builtins.input", return_value="n"):
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_DECLINED"):
                self.c.repair_container(selection)
        self.assertTrue(self.c.op["agent_ready"])
        self.assertNotIn("container_rebuild", self.c.op)
        self.assertFalse(any("rebuild" in call.args[0] for call in self.c.gh.call_args_list))

    def test_rebuild_reconciles_lost_response_without_second_submission(self):
        selection, _ = self.recovery_fixture()
        requests = []
        def gh(args, *unused, **kwargs):
            if args[0] == "api":
                return 0, SHA
            saved = control.read_json(self.c.base / "operations" / TXN / "operation.json")
            self.assertEqual(saved["container_rebuild"]["machine_id"], 98)
            self.assertFalse(saved["agent_ready"])
            requests.append(args)
            raise control.SetupError("TRANSPORT_OUTCOME_UNCONFIRMED", rc=75)
        self.c.gh = gh
        self.c.read_codespace_selection = Mock(return_value=selection)
        self.c.watch_container_rebuild = Mock(side_effect=control.SetupError("CODESPACE_CONTAINER_PENDING", rc=75))
        with patch.object(sys.stdin, "isatty", return_value=True), patch("builtins.input", return_value="y"):
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_PENDING"):
                self.c.repair_container(selection)
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_PENDING"):
                self.c.do_codespace()
        self.assertEqual(requests, [["codespace", "rebuild", "-c", "exact-machine"]])
        self.assertEqual(self.c.watch_container_rebuild.call_count, 2)

    def test_old_rebuild_waits_through_slow_ssh_and_transient_reads(self):
        selection, info = self.recovery_fixture()
        self.c.op["container_rebuild"] = {"machine_id": 98, "requested_at": 1, "episode": "old"}
        self.c.read_codespace_selection = Mock(return_value=selection)
        self.c.gh_json = Mock(side_effect=[
            control.SetupError("PROVIDER_COMMAND_FAILED", http=503),
            dict(info, state="Rebuilding"), info, info])
        clock = [0.]
        def advance(seconds):
            clock[0] += seconds
        probes = []
        def discover(timeout):
            probes.append(timeout)
            advance(35)
            if len(probes) == 1:
                raise control.SetupError("NETWORK_RETRY_REQUIRED")
            self.c.container = {"kind": "ubuntu"}
        self.c.discover_project = discover
        self.c.gh = Mock(side_effect=AssertionError("unexpected rebuild submission"))
        with patch.object(control.time, "monotonic", side_effect=lambda: clock[0]), patch.object(control.time, "sleep", advance):
            self.assertEqual(self.c.do_codespace(), "REBUILT_CONTAINER")
        self.assertEqual(probes, [60, 60])
        self.assertIn("Rebuilding", self.output.getvalue())
        self.assertIn("Available", self.output.getvalue())
        self.assertEqual(self.c.op["recovery_parent"], TXN)

    def test_rebuild_watch_deadline_preserves_request_and_rejects_hard_errors(self):
        selection, info = self.recovery_fixture()
        receipt = {"machine_id": 98, "requested_at": 1, "episode": "old"}
        self.c.op["container_rebuild"] = receipt.copy()
        self.c.gh_json = Mock(return_value=dict(info, state="Rebuilding"))
        clock = [0.]
        def advance(seconds):
            clock[0] += seconds
        with patch.object(control.time, "monotonic", side_effect=lambda: clock[0]), patch.object(control.time, "sleep", advance):
            with self.assertRaisesRegex(control.SetupError, "CONTAINER_PENDING") as pending:
                self.c.watch_container_rebuild(selection)
        self.assertEqual(pending.exception.rc, 75)
        self.assertEqual(clock[0], control.CONTAINER_WATCH_SECONDS)
        self.c.gh_json = Mock(side_effect=control.SetupError("ACCESS_DENIED", http=403))
        with self.assertRaisesRegex(control.SetupError, "ACCESS_DENIED"):
            self.c.watch_container_rebuild(selection)
        self.c.gh_json.assert_called_once()
        self.assertEqual(self.c.op["container_rebuild"], receipt)

    def test_rebuilt_ubuntu_starts_one_pinned_signed_handover(self):
        selection, _ = self.recovery_fixture()
        parent = self.c.op
        parent["container_rebuild"] = {"machine_id": 98, "requested_at": int(control.time.time()),
                                       "episode": self.c.container["episode"]}
        self.c.discover_project = Mock(side_effect=lambda **kw: setattr(self.c, "container", {"kind": "ubuntu"}))
        self.assertEqual(self.c.watch_container_rebuild(selection), "REBUILT_CONTAINER")
        child = self.c.op.copy()
        self.assertNotEqual(child["id"], TXN)
        for key in ("source_sha", "project_sha", "machine", "project_dir", "broker_url"):
            self.assertEqual(child[key], parent[key])
        self.assertFalse(child["committed"])
        self.assertNotIn("agent_ready", child)
        self.assertNotIn("git_bridge_ready", child)
        self.assertEqual(child["recovery_parent"], TXN)
        self.c.op = parent
        self.assertEqual(self.c.rebuilt_handover(selection), "REBUILT_CONTAINER")
        self.assertEqual(self.c.op, child)
        self.assertEqual(self.c.config["operation"], child["id"])

    def test_rebuild_in_recovery_again_has_actionable_terminal_failure(self):
        selection, _ = self.recovery_fixture()
        self.c.op["container_rebuild"] = {"machine_id": 98, "requested_at": int(control.time.time()), "episode": "old"}
        self.c.discover_project = Mock()
        with self.assertRaisesRegex(control.SetupError, "CONTAINER_BUILD_FAILED"):
            self.c.watch_container_rebuild(selection)
        self.assertNotIn("container_rebuild", self.c.op)
        self.assertEqual(self.c.op["previous_container_rebuild"]["episode"], "old")
        self.c.op["container_rebuild"] = {"machine_id": 98, "episode": self.c.container["episode"], "requested_at": 1}
        with self.assertRaisesRegex(control.SetupError, "CONTAINER_UNCONFIRMED"):
            self.c.watch_container_rebuild(selection)
        self.assertEqual(self.c.config["operation"], TXN)

    def test_project_discovery_preserves_retained_path_and_rejects_ambiguity(self):
        self.c.op.update(machine="exact-machine", hosting_login="host-owner")
        def reply(paths):
            return (0, json.dumps({"canonical":control.CANONICAL,"projects":paths,"container":{"kind":"ubuntu"}}))
        self.c.gh = Mock(return_value=reply(["/workspaces/Unity-Game-Aris"]))
        self.assertEqual(self.c.discover_project(), "/workspaces/Unity-Game-Aris")
        self.c.gh = Mock(return_value=reply(["/workspaces/aariskgdhaa"]))
        with self.assertRaisesRegex(control.SetupError,"CANONICAL_PROJECT_PATH_CHANGED"):
            self.c.discover_project()
        self.c.gh = Mock(return_value=reply(["/workspaces/a","/workspaces/b"]))
        with self.assertRaisesRegex(control.SetupError,"CANONICAL_PROJECT_SELECTION_UNCONFIRMED"):
            self.c.discover_project()

    def test_project_discovery_refuses_paths_outside_workspace_root(self):
        self.c.op.update(machine="exact-machine", hosting_login="host-owner")
        self.c.gh = Mock(return_value=(0,json.dumps({"canonical":control.CANONICAL,"projects":["/workspaces/../home/private"]})))
        with self.assertRaisesRegex(control.SetupError,"CANONICAL_PROJECT_SELECTION_UNCONFIRMED"):
            self.c.discover_project()

    def test_cf_can_follow_committed_cd_without_losing_remote_setup_receipt(self):
        self.c.op.update(command="codespace", committed=True, status="WAITING_FOR_UNITY_LOGIN", machine="same-codespace")
        self.c.save()
        self.c.load_operation("cf")
        self.assertEqual(self.c.op["command"], "cf")
        self.assertNotEqual(self.c.op["id"], TXN)
        self.assertEqual(self.c.config["project_operation"], TXN)
        self.c.op["status"] = "COMPLETE"
        self.c.config["active"] = {"machine": "same-codespace"}
        self.c.config["desired_broker"] = {"state": "CONNECTED"}
        self.c.save()
        self.c.load_operation("codespace")
        self.assertEqual(self.c.op["id"], TXN)
        self.assertEqual(self.c.op["status"], "WAITING_FOR_UNITY_LOGIN")

    def test_broker_pending_cd_selects_new_host_instead_of_resuming_old_setup(self):
        project = {**self.c.op, "command": "codespace", "committed": True,
                   "status": "PROVISIONING", "machine": "stopped-codespace"}
        control.atomic_json(self.c.base / "operations" / TXN / "operation.json", project)
        self.c.config.update(project_operation=TXN, operation="d" * 32,
                             active={"machine": "stopped-codespace"},
                             desired_broker={"state": "CF_READY_CODESPACE_PENDING"})
        control.atomic_json(self.c.base / "operations" / ("d" * 32) / "operation.json", {"status": "COMPLETE", "command": "cf"})
        self.c.load_operation("codespace")
        self.assertNotEqual(self.c.op["id"], TXN)
        self.assertNotIn("machine", self.c.op)

    def test_shell_shortcuts_preserve_directory_arguments(self):
        script = Path(__file__).with_name("termux_functions.sh")
        code = 'source "$1"; _aaris_control() { printf "CONTROL:%s\\n" "$*"; }; cd "$2"; pwd; CCF; CD --status; cd --status; cd; cd resume; CD resume; cd ..; pwd'
        result = subprocess.run(["bash", "--noprofile", "--norc", "-ic", code, "aaris-test", str(script), str(self.base)],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, check=True)
        self.assertIn(str(self.base), result.stdout)
        self.assertIn("CONTROL:cf", result.stdout)
        self.assertEqual(result.stdout.count("CONTROL:codespace --status"), 2)
        self.assertIn("CONTROL:codespace\n", result.stdout)
        self.assertEqual(result.stdout.count("CONTROL:codespace --resume"), 2)

    def test_shortcuts_install_over_old_aliases_without_bash_parse_error(self):
        script = Path(__file__).with_name("termux_functions.sh")
        code = 'alias cf="echo OLD"; alias cd="echo OLD"; source "$1"; _aaris_control() { printf "CONTROL:%s\\n" "$*"; }; cf; cd "$2"; pwd'
        result = subprocess.run(["bash", "--noprofile", "--norc", "-ic", code, "aaris-test", str(script), str(self.base)],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, check=True)
        self.assertIn("CONTROL:cf", result.stdout)
        self.assertNotIn("syntax error", result.stderr)
        self.assertIn(str(self.base), result.stdout)


class TerminalOnlyTests(unittest.TestCase):
    """Authorization, interruption and execution evidence for saved terminals."""

    setUp = ControllerTests.setUp
    tearDown = ControllerTests.tearDown

    def terminal_fixture(self):
        self.c.terminal_only = True
        self.c.op.update(command="codespace", machine="selected-machine", broker_url=NEW,
                         hosting_login="hosting-owner", hosting_profile=str(self.base / "saved-host"))
        self.c.config["desired_broker"] = {"broker_url": NEW}
        self.c.credentials()
        self.c.save()

    def test_terminal_auth_never_starts_device_login(self):
        self.c.terminal_only = True
        self.c.github_user = Mock(return_value={})
        self.c.runner.run = Mock(side_effect=AssertionError("interactive login forbidden"))
        with self.assertRaisesRegex(control.SetupError, "SAVED_GITHUB_AUTHORIZATION_REQUIRED_NO_LOGIN"):
            self.c.auth(self.base / "missing-host")
        self.c.runner.run.assert_not_called()

    def test_terminal_command_stops_before_any_project_or_unity_work(self):
        self.terminal_fixture()
        self.c.request_json = Mock(return_value={"transaction_protocol": 1})
        self.c.ensure_master = Mock(return_value=True)
        self.c.ensure_terminal_broker = Mock()
        self.c.prepare_agent = Mock()
        self.c.commit_agent = Mock(side_effect=lambda: self.c.op.update(agent_ready=True))
        self.c.remember_broker_variables = Mock()
        self.c.publish_connection = Mock(side_effect=lambda broker: self.c.op.update(committed=True))
        self.c.verify_terminal_command = Mock()
        self.c.restore_handoff = Mock()
        self.c.discover_project = Mock(side_effect=AssertionError("no project provisioning"))
        self.c.latest_sha = Mock(side_effect=AssertionError("no project fetch"))
        self.c.auth = Mock(side_effect=AssertionError("no login"))
        self.c.do_codespace()
        self.c.ensure_master.assert_called_once_with(allow_login=False)
        self.c.verify_terminal_command.assert_called_once_with()
        self.assertEqual(self.c.op["status"], "TERMINAL_READY")
        self.assertNotIn("git_bridge_ready", self.c.op)
        self.c.auth.assert_not_called()

    def test_new_connection_waits_for_real_terminal_probe_before_publishing_login(self):
        self.terminal_fixture()
        self.c.saved_handover = True
        self.c.terminal_only = False
        self.c.op["agent_ready"] = True
        self.c.ensure_master = Mock(return_value=True)
        self.c.ensure_terminal_broker = Mock()
        self.c.verify_terminal_command = Mock(side_effect=control.SetupError("TERMINAL_PROBE_STILL_PENDING"))
        self.c.publish_connection = Mock()
        self.c.discover_project = Mock()
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_PROBE_STILL_PENDING"):
            self.c.do_codespace()
        self.c.publish_connection.assert_not_called()
        self.c.discover_project.assert_not_called()

    def test_terminal_requires_saved_selection_without_creating_one(self):
        self.c.auth = Mock(side_effect=AssertionError("no login"))
        self.c.do_codespace_selection = Mock(side_effect=AssertionError("no new machine"))
        with self.assertRaisesRegex(control.SetupError, "SAVED_CODESPACE_SELECTION_REQUIRED_NO_LOGIN"):
            self.c.execute("codespace", terminal_only=True)
        self.c.do_codespace_selection.assert_not_called()
        self.c.auth.assert_not_called()

    def test_superseded_precommit_candidate_needs_no_old_ssh_or_login(self):
        self.terminal_fixture()
        before = self.c.secrets_file().read_bytes()
        identity = {"ok": True, "machine": "selected-machine", "transaction_id": TXN,
                    "generation": 1, "active_generation": 0, "selected": False}
        self.c.terminal_transaction = Mock(side_effect=[dict(identity, state="draining"),
                                                        dict(identity, state="aborted")])
        self.c.remote_transaction = Mock(side_effect=AssertionError("no old SSH"))
        self.c.github_user = Mock(side_effect=AssertionError("no old GitHub account"))
        self.c.retire_superseded_candidate()
        self.assertEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual(self.c.op["retirement"], "BROKER_PRECOMMIT_ABORT_VERIFIED")
        self.assertEqual(before, self.c.secrets_file().read_bytes())
        self.c.remote_transaction.assert_not_called()

    def test_lost_superseded_abort_is_read_back_and_active_race_stays_blocked(self):
        self.terminal_fixture()
        identity = {"ok": True, "machine": "selected-machine", "transaction_id": TXN,
                    "generation": 1, "active_generation": 0, "selected": False}
        self.c.terminal_transaction = Mock(side_effect=[dict(identity, state="draining"),
            control.SetupError("NETWORK_RETRY_REQUIRED"),
            dict(identity, state="committed", active_generation=1)])
        with self.assertRaisesRegex(control.SetupError, "PENDING_HANDOVER_ABORT_UNCONFIRMED"):
            self.c.retire_superseded_candidate()
        self.assertNotEqual(self.c.op["status"], "CANCELLED")
        self.assertEqual([call.args[0] for call in self.c.terminal_transaction.call_args_list],
                         ["status", "abort", "status"])

    def test_terminal_does_not_resume_pending_account_selection(self):
        self.c.op["status"] = "COMPLETE"
        self.c.save()
        self.c.installed_sha = Mock(return_value=SHA)
        self.c.load_codespace_selection({})
        self.c.do_codespace_selection = Mock(side_effect=AssertionError("no account selection"))
        self.c.auth = Mock(side_effect=AssertionError("no login"))
        with self.assertRaisesRegex(control.SetupError, "CODESPACE_SELECTION_STILL_PENDING_NO_LOGIN"):
            self.c.execute("codespace", terminal_only=True)
        self.c.do_codespace_selection.assert_not_called()

    def test_empty_fenced_drain_needs_no_old_receipt_or_host(self):
        self.terminal_fixture()
        self.c.remote_transaction = Mock(side_effect=[
            {"state": "DRAINING", "drain_verified": True}, {"state": "READY"}])
        self.c.request_json = Mock(side_effect=AssertionError("old receipt is not needed"))
        self.c.offline_host_state = Mock(side_effect=AssertionError("old account is not needed"))
        self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        self.c.offline_host_state.assert_not_called()

    def test_previous_host_missing_auth_refuses_instead_of_opening_login(self):
        self.terminal_fixture()
        self.c.github_user = Mock(return_value={})
        self.c.previous_host_login_needed = Mock(return_value=True)
        self.c.auth = Mock(side_effect=AssertionError("no login"))
        with self.assertRaisesRegex(control.SetupError, "PREVIOUS_HOST_ACCESS_DISABLED"):
            self.c.previous_host_profile({"hosting_user_id": 7, "hosting_login": "old-owner",
                                          "hosting_profile": "old-profile"})
        self.c.auth.assert_not_called()

    def test_detach_requires_explicit_current_invocation_flag(self):
        self.terminal_fixture()
        self.c.terminal_transaction = Mock(side_effect=AssertionError("no silent retirement"))
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_DETACH_EXPLICIT_OPTION_REQUIRED"):
            self.c.detach_previous_terminal()
        self.c.terminal_transaction.assert_not_called()

    def test_detach_lost_response_replays_exact_saved_snapshot_without_old_account(self):
        self.terminal_fixture()
        self.c.detach_stale = True
        snapshot = {"candidate": {"transaction_id": TXN, "machine": "selected-machine", "generation": 1},
                    "snapshot_sha256": "e" * 64, "claims": [{"id": "expired-job", "started_at": 1}]}
        inspection = {"detach_protocol": 1, "eligible": True, "generation": 1, "snapshot": snapshot}
        self.c.terminal_transaction = Mock(side_effect=[inspection, control.SetupError("NETWORK_RETRY_REQUIRED")])
        self.c.offline_host_state = Mock(side_effect=AssertionError("no old account"))
        with self.assertRaisesRegex(control.SetupError, "NETWORK_RETRY_REQUIRED"):
            self.c.detach_previous_terminal()
        saved = control.read_json(self.c.base / "operations" / TXN / "operation.json")
        self.assertEqual(saved["terminal_detach_intent"]["snapshot"], snapshot)
        self.c.op = saved
        self.c.terminal_transaction = Mock(return_value={"detached": True, "receipt": {"outcome_unknown": 1}})
        self.c.detach_previous_terminal()
        self.c.terminal_transaction.assert_called_once_with("detach-stale", confirmation="retain_outcome_unknown", snapshot=snapshot)
        self.c.offline_host_state.assert_not_called()
        self.assertNotIn("token", json.dumps(saved["terminal_detach_intent"]))

    def test_empty_drain_after_lost_retirement_finishes_saved_intent_before_resume(self):
        self.terminal_fixture()
        self.c.op["terminal_detach_intent"] = {"confirmation": "retain_outcome_unknown", "snapshot": {
            "candidate": {"transaction_id": TXN, "machine": "selected-machine"}}}
        order = []
        self.c.detach_previous_terminal = Mock(side_effect=lambda: order.append("reconcile-original-detach"))
        def remote(action):
            order.append(action)
            return {"state": "DRAINING", "drain_verified": True} if action == "recheck-drain" else {"state": "READY"}
        self.c.remote_transaction = Mock(side_effect=remote)
        self.c.request_json = Mock(side_effect=AssertionError("no old host lookup"))
        self.assertEqual(self.c.recover_expired_drain(), {"state": "READY"})
        self.assertEqual(order, ["reconcile-original-detach", "recheck-drain", "resume"])

    def test_live_probe_lost_reply_preserves_id_and_requires_actual_exit_and_output(self):
        self.terminal_fixture()
        self.c.terminal_transaction = Mock(side_effect=control.SetupError("NETWORK_RETRY_REQUIRED"))
        with self.assertRaisesRegex(control.SetupError, "NETWORK_RETRY_REQUIRED"):
            self.c.verify_terminal_command()
        ident = self.c.op["terminal_probe_pending"]["id"]
        self.c.terminal_transaction = Mock(side_effect=[
            {"generation": 1, "probe": {"id": ident, "status": "running"}},
            {"generation": 1, "probe": {"id": ident, "status": "completed", "exit_code": 0, "output": "/workspaces\n"}}])
        with patch.object(control.time, "sleep"):
            self.c.verify_terminal_command()
        self.assertTrue(all(call.kwargs["probe_id"] == ident for call in self.c.terminal_transaction.call_args_list))
        self.assertNotIn("terminal_probe_pending", self.c.op)
        self.assertEqual(self.c.op["terminal_probe_receipt"]["exit_code"], 0)

    def test_historical_ready_or_wrong_probe_output_is_not_live_success(self):
        self.terminal_fixture()
        ident = "terminal_probe_" + "d" * 32
        self.c.op["terminal_probe_pending"] = {"id": ident}
        self.c.terminal_transaction = Mock(return_value={"generation": 1,
            "probe": {"id": ident, "status": "completed", "exit_code": 0, "output": "/wrong\n"}})
        with self.assertRaisesRegex(control.SetupError, "TERMINAL_PROBE_FAILED"):
            self.c.verify_terminal_command()
        self.assertNotIn("terminal_verified_at", self.c.op)


class ProcessOwnershipTests(unittest.TestCase):
    def test_transport_cancel_stops_owned_process_but_leaves_unrelated_alive(self):
        with tempfile.TemporaryDirectory() as directory:
            runner = control.Runner(Path(directory), control.Reporter(io.StringIO()))
            unrelated = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"], start_new_session=True)
            try:
                with self.assertRaisesRegex(control.SetupError, "TRANSPORT_OUTCOME_UNCONFIRMED"):
                    runner.run([sys.executable, "-c", "import time; time.sleep(30)"], transport_limit=0.2)
                self.assertFalse(runner.children)
                self.assertIsNone(unrelated.poll())
            finally:
                unrelated.terminate()
                unrelated.wait(timeout=5)


if __name__ == "__main__":
    unittest.main()
