#!/usr/bin/env python3
"""Failure-oriented bootstrap tests. No GitHub, Cloudflare or SSH calls."""
import base64
import contextlib
import copy
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import shlex
import sys
import tempfile
import time
from types import SimpleNamespace
import unittest
import urllib.error
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("bootstrap_transaction", ROOT / "bootstrap_transaction.py")
bootstrap = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bootstrap)
TX, SOURCE, MACHINE = "a" * 32, "b" * 40, "codespace-transaction-test"


def response(code=0, value=None, stderr=""):
    stdout = json.dumps(value) if not isinstance(value, str) else value
    return subprocess.CompletedProcess([], code, stdout or "", stderr)


class BootstrapTests(unittest.TestCase):
    def test_definite_write_denial_is_not_unknown_outcome(self):
        for status in (400, 401, 403, 404, 409, 422, 429):
            with self.subTest(status=status), patch.object(bootstrap, "run", return_value=response(1, "private provider payload", "HTTP " + str(status))) as runner:
                with self.assertRaises(bootstrap.Failure) as caught:
                    bootstrap.api("repos/owner/repo/codespaces", "POST", {}, check=False)
                self.assertEqual(caught.exception.http, status)
                self.assertEqual(runner.call_count, 1)

    def test_unknown_write_is_never_automatically_resent(self):
        for stderr in ("connection closed", "HTTP 503"):
            with patch.object(bootstrap, "run", return_value=response(1, "", stderr)) as runner:
                self.assertIsNone(bootstrap.api("write", "POST", {}, check=False))
                self.assertEqual(runner.call_count, 1)

    def test_failed_read_retries_but_auth_denial_stops(self):
        with patch.object(bootstrap, "run", side_effect=[response(1, "", "network"), response(1, "", "HTTP 403")]) as runner, patch.object(bootstrap.time, "sleep"), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaises(bootstrap.Failure) as caught:
                bootstrap.api("user")
            self.assertEqual(caught.exception.http, 403)
            self.assertEqual(runner.call_count, 2)

    def test_auth_redirect_is_rejected_without_second_request(self):
        opener = Mock()
        opener.open.side_effect = urllib.error.HTTPError("https://example.invalid", 302, "redirect", {}, None)
        with patch.object(bootstrap.urllib.request, "build_opener", return_value=opener) as build:
            with self.assertRaises(bootstrap.Failure) as caught:
                bootstrap.request("https://example.invalid", bearer="private-credential")
        self.assertEqual(caught.exception.http, 302)
        self.assertEqual(opener.open.call_count, 1)
        handler = build.call_args.args[0]
        self.assertIsInstance(handler, bootstrap.NoRedirect)
        self.assertIsNone(handler.redirect_request(None, None, 302, "", {}, "https://other.invalid"))

    def test_create_uses_reviewed_canonical_source_not_host_fork(self):
        existing = {"name": MACHINE, "display_name": "aaris-setup-" + TX[:16],
                    "repository": {"full_name": bootstrap.CANONICAL}}
        values = [{"login": "hosting-account"}, {"codespaces": []},
                  {"machines": [{"name": "standardLinux32gb"}]}, None,
                  {"codespaces": [existing]}]
        with patch.object(bootstrap, "api", side_effect=values) as api, patch.object(bootstrap, "verify_minimal_devcontainer") as verify, patch.object(bootstrap.time, "sleep"), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(bootstrap.choose_machine(TX, "hosting-account", "auto", SOURCE), MACHINE)
        verify.assert_called_once_with(SOURCE)
        writes = [call for call in api.call_args_list if len(call.args) > 1 and call.args[1] == "POST"]
        self.assertEqual(len(writes), 1)
        self.assertEqual(writes[0].args[0], "repos/" + bootstrap.CANONICAL + "/codespaces")
        self.assertEqual(writes[0].args[2]["ref"], SOURCE)
        self.assertFalse(any("fork" in call.args[0] for call in api.call_args_list))

    def test_exact_existing_machine_does_not_create_or_restart(self):
        values = [{"login": "hosting-account"}, {"name": MACHINE, "owner": {"login": "hosting-account"},
                  "repository": {"full_name": "hosting-account/"+bootstrap.REPO_NAME}},
                  {"fork":True,"parent":{"full_name":bootstrap.CANONICAL}}]
        with patch.object(bootstrap, "api", side_effect=values) as api, contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(bootstrap.choose_machine(TX, "hosting-account", MACHINE, SOURCE), MACHINE)
        self.assertEqual(api.call_count, 3)
        self.assertEqual(api.call_args_list[1].args, ("user/codespaces/" + MACHINE,))

    def test_new_request_preserves_old_and_reconciles_its_own_display(self):
        old={"name":"old-stopped-machine","repository":{"full_name":bootstrap.CANONICAL}}
        ours={"name":MACHINE,"display_name":"aaris-setup-"+TX[:16],"repository":{"full_name":bootstrap.CANONICAL}}
        with patch.object(bootstrap,"api",side_effect=[{"login":"hosting-account"},{"codespaces":[old,ours]}]) as api, contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(bootstrap.choose_machine(TX,"hosting-account","new",SOURCE),MACHINE)
            self.assertEqual(api.call_count,2)

    def test_unrelated_same_name_repository_cannot_be_selected(self):
        info={"name":MACHINE,"repository":{"full_name":"hosting-account/"+bootstrap.REPO_NAME}}
        with patch.object(bootstrap,"api",return_value={"fork":False}):
            with self.assertRaisesRegex(bootstrap.Failure,"NOT_CANONICAL_FORK"):
                bootstrap.verified_machine(info)

    def test_stopped_legacy_hooks_require_review_before_start(self):
        with patch.object(bootstrap, "api", return_value={"state": "Shutdown", "devcontainer_path": ".devcontainer/devcontainer.json"}) as api:
            with self.assertRaisesRegex(bootstrap.Failure, "EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.wait_available(MACHINE, TX, SOURCE)
        self.assertEqual(api.call_count, 1)

    def test_start_quota_denial_is_reported_once(self):
        info = {"state": "Stopped", "display_name": "aaris-setup-" + TX[:16],
                "name": MACHINE, "id": 81, "owner": {"id": 7, "login": "hosting-account"},
                "repository": {"id": int(bootstrap.REPOSITORY_ID), "full_name": bootstrap.CANONICAL},
                "devcontainer_path": bootstrap.DEVCONTAINER,
                "git_status": {"ref": SOURCE, "has_uncommitted_changes": False, "has_unpushed_changes": False}}
        with patch.object(bootstrap, "api", side_effect=[info, info, bootstrap.Failure("TURBO_PROVIDER_REQUEST_REJECTED", 403)]) as api, \
             patch.object(bootstrap, "review_stopped_startup", return_value=SOURCE), \
             patch.object(bootstrap, "canonical_startup_main", return_value=SOURCE):
            with self.assertRaises(bootstrap.Failure) as caught:
                bootstrap.wait_available(MACHINE, TX, SOURCE)
        self.assertEqual(caught.exception.http, 403)
        self.assertEqual(sum(len(call.args) > 1 and call.args[1] == "POST" for call in api.call_args_list), 1)

    def test_source_must_be_canonical_main_ancestor_and_actual_checkout(self):
        with patch.object(bootstrap, "run", return_value=response(value=SOURCE + "\n")), patch.object(bootstrap, "api", side_effect=[{"object": {"sha": "c" * 40}}, {"status": "diverged", "merge_base_commit": {"sha": "d" * 40}}]):
            with self.assertRaisesRegex(bootstrap.Failure, "SOURCE_NOT_CANONICAL_MAIN_HISTORY"):
                bootstrap.validate_source({"AARIS_SOURCE_SHA": SOURCE})
        with patch.object(bootstrap, "run", return_value=response(value="c" * 40)), patch.object(bootstrap, "api") as api:
            with self.assertRaisesRegex(bootstrap.Failure, "CHECKOUT_SOURCE_MISMATCH"):
                bootstrap.validate_source({"AARIS_SOURCE_SHA": SOURCE})
            api.assert_not_called()

    def test_devcontainer_with_early_lfs_hook_is_rejected(self):
        data = json.loads((ROOT.parents[1] / bootstrap.DEVCONTAINER).read_text())
        data["postCreateCommand"] = "git lfs pull"
        with patch.object(bootstrap, "api", return_value={"content": base64.b64encode(json.dumps(data).encode()).decode()}):
            with self.assertRaisesRegex(bootstrap.Failure, "UNITY_FIRST_DEVCONTAINER_REQUIRED"):
                bootstrap.verify_minimal_devcontainer(SOURCE)

    def test_lost_stage_response_replays_exact_payload_after_confirmed_absence(self):
        missing = {"transaction_id": TX, "state": "NOT_FOUND"}
        ready = {"transaction_id": TX, "state": "PREPARED", "machine": MACHINE, "generation": 2}
        values = [response(75, ""), response(value=missing), response(), response(value=ready)]
        with patch.object(bootstrap, "run", side_effect=values) as runner, patch.object(bootstrap.time, "sleep"), contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(bootstrap.install_and_observe(MACHINE, TX, 2, "immutable-private-payload", True), 0)
        payloads = [call.kwargs["payload"] for call in runner.call_args_list if "payload" in call.kwargs]
        self.assertEqual(payloads, ["immutable-private-payload"] * 2)
        self.assertNotIn("immutable-private-payload", output.getvalue())

    def test_remote_status_identity_is_mandatory(self):
        for key, wrong in (("transaction_id", "c" * 32), ("machine", "other-machine"), ("generation", 9)):
            status = {"transaction_id": TX, "state": "READY", "machine": MACHINE, "generation": 2, key: wrong}
            with self.subTest(key=key), patch.object(bootstrap, "run", side_effect=[response(), response(value=status)]), contextlib.redirect_stdout(io.StringIO()) as output:
                with self.assertRaises(bootstrap.Failure):
                    bootstrap.install_and_observe(MACHINE, TX, 2, "payload", True)
                self.assertNotIn("TURBO_TRANSACTION_READY", output.getvalue())

    def test_raw_remote_markers_do_not_override_reconcile_failure(self):
        status = {"transaction_id": TX, "state": "RECONCILE_REQUIRED", "machine": MACHINE, "generation": 2}
        values = [response(value="TURBO_TRANSACTION_READY\nTURBO_PRIVATE_SECRET=private\n"), response(value=status)]
        with patch.object(bootstrap, "run", side_effect=values), contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaisesRegex(bootstrap.Failure, "RECONCILE_REQUIRED"):
                bootstrap.install_and_observe(MACHINE, TX, 2, "payload", True)
        self.assertNotIn("READY", output.getvalue())
        self.assertNotIn("private", output.getvalue())

    def test_status_wrapper_uses_passwd_home_with_wrong_ssh_home(self):
        import os
        import pwd
        command=shlex.split(bootstrap.remote_invocation(TX,"status"))
        self.assertEqual(command[:2],["python3","-c"])
        with tempfile.TemporaryDirectory(prefix="aaris-bootstrap-test-",dir="/tmp") as fixture, \
             patch.dict(os.environ,{"HOME":"/root/wrong-ssh-home"}), \
             patch.object(pwd,"getpwuid",return_value=SimpleNamespace(pw_dir=fixture)), \
             patch.object(sys,"argv",[]), contextlib.redirect_stdout(io.StringIO()) as output:
            exec(compile(command[2],"remote-status-wrapper","exec"),{})
        self.assertEqual(json.loads(output.getvalue()),{"transaction_id":TX,"state":"NOT_FOUND"})

    def test_migrated_identity_requires_exact_new_owner_ids_and_dispatch(self):
        env={"GITHUB_REPOSITORY":bootstrap.CANONICAL,"GITHUB_REPOSITORY_ID":"1476186335",
             "GITHUB_ACTOR":"sundamunda299-rok","GITHUB_ACTOR_ID":"362433507",
             "GITHUB_EVENT_NAME":"workflow_dispatch","INPUT_TRANSACTION_ID":TX,
             "INPUT_CREDENTIAL_SECRET":"AARIS_STAGE_"+TX.upper(),
             "AARIS_CANDIDATE_CREDENTIAL":json.dumps({"hosting_token":"gho_"+"x"*40,"agent_token":"1"*64}),
             "INPUT_BROKER":"https://aaris-turbo-unity-game-aris.example.workers.dev","EXPECTED_HOST_LOGIN":"hosting-account"}
        with patch.dict(os.environ,{},clear=True), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(bootstrap.identities(env)[0],TX)
        for key,wrong in (("GITHUB_REPOSITORY","sundamunda289-art/Unity-Game-Aris"),
                          ("GITHUB_REPOSITORY_ID","1443109769"),("GITHUB_ACTOR_ID","353065137"),
                          ("GITHUB_ACTOR","unrelated-user"),("GITHUB_EVENT_NAME","issue_comment")):
            with self.subTest(key=key), self.assertRaisesRegex(bootstrap.Failure,"CANONICAL_OWNER_REQUIRED"):
                bootstrap.identities({**env,key:wrong})
        with patch.dict(os.environ,{},clear=True), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaisesRegex(bootstrap.Failure,"INVALID_BROKER"):
                bootstrap.identities({**env,"INPUT_BROKER":"https://aaris-turbo-terminal.example.workers.dev"})

    def test_oidc_claims_reject_previous_repository_actor_and_issue_trigger(self):
        claims={"iss":"https://token.actions.githubusercontent.com","aud":"aaris-turbo-bootstrap-v1",
                "repository":bootstrap.CANONICAL,"repository_id":"1476186335","actor_id":"362433507",
                "ref":"refs/heads/main","workflow_ref":bootstrap.CANONICAL+"/.github/workflows/aaris-turbo-bootstrap.yml@refs/heads/main",
                "event_name":"workflow_dispatch","exp":int(time.time())+300}
        def token_for(values):
            return "header."+base64.urlsafe_b64encode(json.dumps(values).encode()).decode().rstrip("=")+".signature"
        env={"ACTIONS_ID_TOKEN_REQUEST_URL":"https://example.invalid?test=1","ACTIONS_ID_TOKEN_REQUEST_TOKEN":"fixture-private"}
        with patch.dict(os.environ,env), patch.object(bootstrap,"request",return_value={"value":token_for(claims)}):
            self.assertEqual(bootstrap.oidc(),token_for(claims))
        for key,wrong in (("repository","sundamunda289-art/Unity-Game-Aris"),("repository_id","1443109769"),
                          ("actor_id","353065137"),("event_name","issue_comment"),("ref","refs/heads/other")):
            with self.subTest(key=key), patch.dict(os.environ,env), \
                 patch.object(bootstrap,"request",return_value={"value":token_for({**claims,key:wrong})}), \
                 self.assertRaises(bootstrap.Failure):
                bootstrap.oidc()

    def test_old_repository_basename_is_not_an_eligible_migration_target(self):
        values=[{"login":"hosting-account"},{"name":MACHINE,"owner":{"login":"hosting-account"},
                "repository":{"full_name":"hosting-account/aariskgdhaa"}}]
        with patch.object(bootstrap,"api",side_effect=values) as api, contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaisesRegex(bootstrap.Failure,"EXACT_MACHINE_NOT_FOUND"):
                bootstrap.choose_machine(TX,"hosting-account",MACHINE,SOURCE)
        self.assertEqual(api.call_count,2)

    def test_definite_create_rejection_is_a_safe_pre_agent_failure(self):
        progress={}
        values=[{"login":"hosting-account"},{"codespaces":[]},
                {"machines":[{"name":"standardLinux32gb"}]},
                bootstrap.Failure("TURBO_PROVIDER_REQUEST_REJECTED",403)]
        with patch.object(bootstrap,"api",side_effect=values) as api, \
             patch.object(bootstrap,"verify_minimal_devcontainer"), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaises(bootstrap.Failure) as caught:
                bootstrap.choose_machine(TX,"hosting-account","new",SOURCE,progress)
            receipt=bootstrap.pre_agent_failure_receipt(TX,SOURCE,"hosting-account",progress,caught.exception)
        self.assertEqual(receipt["create_outcome"],"REJECTED")
        self.assertIs(receipt["retry_safe"],True)
        self.assertIs(receipt["agent_prepare_sent"],False)
        self.assertEqual(sum(len(c.args)>1 and c.args[1]=="POST" for c in api.call_args_list),1)

    def test_read_denial_after_unknown_create_cannot_authorize_a_retry(self):
        progress={}
        values=[{"login":"hosting-account"},{"codespaces":[]},
                {"machines":[{"name":"standardLinux32gb"}]},None,
                bootstrap.Failure("TURBO_PROVIDER_REQUEST_REJECTED",403)]
        with patch.object(bootstrap,"api",side_effect=values) as api, \
             patch.object(bootstrap,"verify_minimal_devcontainer"),patch.object(bootstrap.time,"sleep"), \
             contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaises(bootstrap.Failure) as caught:
                bootstrap.choose_machine(TX,"hosting-account","new",SOURCE,progress)
            receipt=bootstrap.pre_agent_failure_receipt(TX,SOURCE,"hosting-account",progress,caught.exception)
        self.assertEqual(receipt["create_outcome"],"UNKNOWN")
        self.assertIs(receipt["retry_safe"],False)
        self.assertEqual(sum(len(c.args)>1 and c.args[1]=="POST" for c in api.call_args_list),1)

    def test_main_does_not_issue_safe_receipt_after_grant_request(self):
        with patch.object(bootstrap,"identities",return_value=(TX,True,"1"*64,"https://aaris-turbo-unity-game-aris.example.workers.dev","hosting-account")), \
             patch.object(bootstrap,"validate_source",return_value=SOURCE), \
             patch.object(bootstrap,"request",side_effect=[{"service":"aaris-turbo","transaction_protocol":1},bootstrap.Failure("TURBO_HTTP_REQUEST_FAILED",503)]), \
             patch.object(bootstrap,"choose_machine",return_value=MACHINE),patch.object(bootstrap,"wait_available"), \
             patch.object(bootstrap,"oidc",return_value="fixture-private-oidc"),contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaises(bootstrap.Failure):
                bootstrap.main()
        self.assertNotIn("TURBO_PRE_AGENT_FAILURE",output.getvalue())
        self.assertNotIn("fixture-private-oidc",output.getvalue())

    def test_main_failure_receipt_binds_operation_and_retained_machine(self):
        with patch.object(bootstrap,"identities",return_value=(TX,True,"1"*64,"https://aaris-turbo-unity-game-aris.example.workers.dev","hosting-account")), \
             patch.object(bootstrap,"validate_source",return_value=SOURCE), \
             patch.object(bootstrap,"request",return_value={"service":"aaris-turbo","transaction_protocol":1}) as request, \
             patch.object(bootstrap,"choose_machine",return_value=MACHINE), \
             patch.object(bootstrap,"wait_available",side_effect=bootstrap.Failure("TURBO_EXISTING_STARTUP_REVIEW_REQUIRED")), \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaises(bootstrap.Failure):
                bootstrap.main()
        self.assertEqual(request.call_count,1)
        line=next(line for line in output.getvalue().splitlines() if line.startswith("TURBO_PRE_AGENT_FAILURE="))
        encoded=line.split("=",1)[1]
        receipt=json.loads(base64.urlsafe_b64decode(encoded+"="*(-len(encoded)%4)))
        self.assertEqual((receipt["transaction_id"],receipt["source_sha"],receipt["machine"]),(TX,SOURCE,MACHINE))
        self.assertIs(receipt["retry_safe"],True)
        self.assertNotIn("1"*64,json.dumps(receipt))


class SelectedHostStartupTests(unittest.TestCase):
    def setUp(self):
        self.selection = "d" * 32
        self.runtime = "c" * 40
        self.main = "f" * 40
        self.history = ["1" * 40, "2" * 40, self.main]
        self.changed_commits = set()
        self.noncanonical = set()
        self.history_incomplete = False
        self.host = {
            "version": 1, "selection_id": self.selection, "source_sha": SOURCE,
            "machine": MACHINE, "machine_id": 81, "repository": bootstrap.CANONICAL,
            "hosting_login": "hosting-account", "hosting_user_id": 7,
            "created_codespace": True, "create_display_name": "aaris-setup-" + self.selection[:16],
        }
        self.info = {"name": MACHINE, "id": 81, "state": "Shutdown",
            "display_name": self.host["create_display_name"], "devcontainer_path": bootstrap.DEVCONTAINER,
            "owner": {"id": 7, "login": "hosting-account"},
            "repository": {"id": int(bootstrap.REPOSITORY_ID), "full_name": bootstrap.CANONICAL},
            "git_status": {"ref": "main", "ahead": 0, "behind": 2,
                           "has_uncommitted_changes": False, "has_unpushed_changes": False}}
        self.reads = []
        self.post_result = {"state": "Starting"}
        self.source_changed = False
        self.main_moved = False
        self.main_reads = 0
        self.writes = []
        self.progress = {}
        self.reader = Mock(side_effect=self.provider)
        self.checkout = {"version": 1, "root": "/workspaces/Unity-Game-Aris", "head": SOURCE,
                         "files": {}}
        for filename in bootstrap.STARTUP_FILES:
            data = (ROOT.parents[1] / filename).read_bytes()
            self.checkout["files"][filename] = {"sha256": hashlib.sha256(data).hexdigest(), "size": len(data)}
        self.probe = Mock(return_value=self.checkout)
        self.output = io.StringIO()

    def provider(self, path, method="GET", body=None, check=True):
        if method == "POST":
            self.assertEqual(path, "user/codespaces/" + MACHINE + "/start")
            self.writes.append(path)
            if isinstance(self.post_result, Exception):
                raise self.post_result
            return self.post_result
        if path == "user/codespaces/" + MACHINE:
            self.assertTrue(self.reads, "Unexpected extra provider read")
            return self.reads.pop(0)
        if path == "user":
            return {"id": 7, "login": "hosting-account"}
        if path.endswith("/git/ref/heads/main"):
            self.main_reads += 1
            return {"ref": "refs/heads/main", "object": {"type": "commit",
                    "sha": "9" * 40 if self.main_moved and self.main_reads > 1 else self.main}}
        if "/compare/" in path:
            ancestor, descendant = path.split("/compare/", 1)[1].split("?", 1)[0].split("...")
            if ancestor in self.noncanonical:
                return {"status": "diverged", "merge_base_commit": {"sha": "9" * 40}}
            return {"status": "ahead", "merge_base_commit": {"sha": ancestor}, "total_commits": len(self.history),
                    "commits": [{"sha": sha} for sha in (self.history[:-1] if self.history_incomplete else self.history)]}
        if "/contents/" in path:
            filename, revision = path.split("/contents/", 1)[1].split("?ref=")
            self.assertIn(filename, bootstrap.STARTUP_FILES)
            data = (ROOT.parents[1] / filename).read_bytes()
            if (self.source_changed or revision in self.changed_commits) and filename == "Tools/Turbo/ensure_agent.sh":
                data += b"\necho changed-startup\n"
            blob = bootstrap.hashlib.sha1(b"blob " + str(len(data)).encode("ascii") + b"\0" + data).hexdigest()
            return {"type": "file", "path": filename, "encoding": "base64", "sha": blob,
                    "content": base64.b64encode(data).decode()}
        self.fail("Unexpected endpoint: " + path)

    def start(self, *, host=True, reads=None, source=None):
        self.reads = copy.deepcopy(reads or [self.info, self.info, {**self.info, "state": "Available"}])
        if host and self.reads[-1].get("state") == "Available":
            self.reads.append(copy.deepcopy(self.reads[-1]))
        self.output = io.StringIO()
        with patch.object(bootstrap, "api", self.reader), patch.object(bootstrap.time, "sleep"), \
             patch.object(bootstrap, "read_startup_checkout", self.probe), \
             contextlib.redirect_stdout(self.output):
            bootstrap.wait_available(MACHINE, TX, source or self.runtime, self.progress,
                                     selected_host=self.host if host else None, expected_host="hosting-account")
        return self.output.getvalue()

    def assert_refused(self, reason, *, host=True, reads=None):
        with contextlib.redirect_stdout(io.StringIO()) as output, \
             patch.object(bootstrap, "api", self.reader), patch.object(bootstrap.time, "sleep"), \
             patch.object(bootstrap, "read_startup_checkout", self.probe):
            self.reads = copy.deepcopy(reads or [self.info, self.info])
            with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.wait_available(MACHINE, TX, self.runtime, self.progress,
                                         selected_host=self.host if host else None, expected_host="hosting-account")
        self.assertIn("TURBO_STARTUP_REVIEW_REASON=" + reason, output.getvalue())
        self.assertEqual(self.writes, [])
        self.assertNotIn("TURBO_CODESPACE_START_REQUESTED", output.getvalue())

    def test_branch_start_uses_original_selection_not_new_transaction_or_runtime(self):
        original = copy.deepcopy(self.host)
        output = self.start()
        self.assertEqual(self.writes, ["user/codespaces/" + MACHINE + "/start"])
        self.assertEqual(self.progress["start_outcome"], "CONFIRMED")
        self.assertEqual(self.host, original)
        self.assertIn("TURBO_CODESPACE_START_REQUESTED", output)
        self.assertIn("TURBO_CODESPACE_AVAILABLE", output)
        # Every possible commit is checked, including side histories of merges;
        # endpoint equality or simplified path history must never replace this.
        reviewed = [call.args[0].split("?ref=")[1] for call in self.reader.call_args_list if "/contents/" in call.args[0]]
        for sha in [SOURCE, *self.history]:
            self.assertGreaterEqual(reviewed.count(sha), len(bootstrap.STARTUP_FILES))
        self.probe.assert_called_once_with(MACHINE)
        self.assertFalse(any("/commits?" in call.args[0] for call in self.reader.call_args_list))

    def test_exact_commit_ref_has_no_branch_history_guess(self):
        self.info["git_status"] = {"ref": SOURCE, "has_uncommitted_changes": False, "has_unpushed_changes": False}
        self.start()
        self.assertEqual(len(self.writes), 1)
        self.assertFalse(any("/commits?" in call.args[0] for call in self.reader.call_args_list))

    def test_selected_opaque_head_starts_once_then_verifies_actual_distinct_commit(self):
        self.info["git_status"].update(ref="HEAD", ahead=0, behind=0)
        actual = self.history[0]
        self.checkout["head"] = actual

        def local_checkout(machine):
            self.assertEqual(machine, MACHINE)
            self.assertEqual(len(self.writes), 1, "The opaque HEAD label must not be resolved before START")
            return self.checkout

        self.probe.side_effect = local_checkout
        output = self.start()
        self.probe.assert_called_once_with(MACHINE)
        self.assertEqual(self.progress["start_outcome"], "CONFIRMED")
        self.assertIn("TURBO_CODESPACE_AVAILABLE", output)
        paths = [call.args[0] for call in self.reader.call_args_list]
        self.assertTrue(any("/compare/" + actual + "..." in path for path in paths))
        self.assertFalse(any("?ref=HEAD" in path or "/compare/HEAD" in path or "/commits/HEAD" in path for path in paths))

    def test_opaque_head_without_original_creation_proof_cannot_start(self):
        self.info["git_status"].update(ref="HEAD", ahead=0, behind=0)
        self.assert_refused("MISSING_SELECTION_PROVENANCE", host=False)
        self.probe.assert_not_called()

    def test_opaque_head_requires_literal_zero_counters_and_clean_flags(self):
        original = {**self.info["git_status"], "ref": "HEAD", "ahead": 0, "behind": 0}
        for field, value in (("ahead", None), ("ahead", False), ("ahead", "0"),
                             ("behind", None), ("behind", False), ("behind", "0"),
                             ("ahead", 1), ("behind", 1),
                             ("has_uncommitted_changes", True), ("has_unpushed_changes", "false")):
            with self.subTest(field=field, value=value):
                self.info["git_status"] = {**original, field: value}
                with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                    self.start()
                self.assertEqual(self.writes, [])
                self.probe.assert_not_called()

    def test_opaque_head_still_refuses_changed_creation_startup_before_start(self):
        self.info["git_status"].update(ref="HEAD", ahead=0, behind=0)
        self.changed_commits = {SOURCE}
        self.assert_refused("STARTUP_CONTENT_CHANGED")
        self.probe.assert_not_called()

    def test_opaque_head_checks_observed_source_without_assuming_named_main_history(self):
        self.info["git_status"].update(ref="HEAD", ahead=0, behind=0)
        changed = self.history[0]
        self.changed_commits = {changed}
        # An opaque detached checkout has no claimed main-branch interval. The
        # creation review permits START, then the actual source decides grant.
        output = self.start()
        self.assertIn("TURBO_CODESPACE_AVAILABLE", output)
        self.checkout["head"] = changed
        with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
            self.start(reads=[{**self.info, "state": "Available"}])
        self.assertEqual(len(self.writes), 1)
        self.assertIn("TURBO_STARTUP_REVIEW_REASON=STARTUP_CONTENT_CHANGED", self.output.getvalue())
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())

    def test_main_branch_at_original_creation_has_complete_empty_interval(self):
        self.main = SOURCE
        self.history = []
        self.info["git_status"]["behind"] = 0
        self.start()
        self.assertEqual(len(self.writes), 1)
        self.assertFalse(any("/compare/" in call.args[0] for call in self.reader.call_args_list))
        self.assertEqual(self.progress["start_outcome"], "CONFIRMED")

    def test_legacy_same_operation_exact_source_start_is_retained(self):
        self.info.update(display_name="aaris-setup-" + TX[:16])
        self.info["git_status"]["ref"] = SOURCE
        self.start(host=False, source=SOURCE)
        self.assertEqual(len(self.writes), 1)

    def test_old_selection_without_provenance_cannot_adopt_new_transaction(self):
        self.assert_refused("MISSING_SELECTION_PROVENANCE", host=False)

    def test_already_available_still_checks_actual_checkout_before_ready(self):
        self.start(reads=[{**self.info, "state": "Available"}])
        self.probe.assert_called_once_with(MACHINE)
        self.assertTrue(any("/compare/" + SOURCE + "..." in call.args[0] for call in self.reader.call_args_list))
        self.assertEqual(self.writes, [])

    def test_available_unrelated_dirty_project_files_do_not_require_reset(self):
        info = copy.deepcopy(self.info)
        info["state"] = "Available"
        info["git_status"].update(has_uncommitted_changes=True)
        output = self.start(reads=[info])
        self.probe.assert_called_once_with(MACHINE)
        self.assertEqual(self.writes, [])
        self.assertIn("TURBO_CODESPACE_AVAILABLE", output)

    def test_actual_noncanonical_commit_is_refused_after_start(self):
        self.checkout["head"] = "6" * 40
        self.noncanonical.add(self.checkout["head"])
        with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
            self.start()
        self.assertEqual(len(self.writes), 1)
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())

    def test_changed_local_startup_hash_is_refused_again_on_available_retry(self):
        self.checkout["files"]["Tools/Turbo/ensure_agent.sh"]["sha256"] = "0" * 64
        for reads in (None, [{**self.info, "state": "Available"}]):
            with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                self.start(reads=reads)
            self.assertIn("TURBO_STARTUP_REVIEW_REASON=LOCAL_STARTUP_CONTENT_CHANGED", self.output.getvalue())
            self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())
            self.assertEqual(len(self.writes), 1)
        self.assertEqual(self.probe.call_count, 2)

    def test_probe_failure_after_unknown_start_never_resends_start(self):
        self.post_result = None
        self.probe.side_effect = bootstrap.Failure("TURBO_EXISTING_STARTUP_REVIEW_REQUIRED")
        with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
            self.start(reads=[self.info, self.info, self.info, {**self.info, "state": "Starting"},
                              {**self.info, "state": "Available"}])
        self.assertEqual(len(self.writes), 1)
        self.assertEqual(self.progress["start_outcome"], "CONFIRMED")
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())

    def test_missing_probe_after_accepted_or_unknown_start_has_bounded_read_only_retries(self):
        available = {**self.info, "state": "Available"}
        for accepted in ({"state": "Starting"}, None):
            with self.subTest(start_response=accepted):
                self.post_result = accepted
                self.writes.clear()
                self.probe.reset_mock()
                self.probe.return_value = None
                with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                    self.start(reads=[self.info, self.info, self.info, available, available, available])
                self.assertEqual(len(self.writes), 1)
                self.assertEqual(self.probe.call_count, 3)
                self.assertEqual(self.progress["start_outcome"], "CONFIRMED")
                self.assertIn("TURBO_STARTUP_REVIEW_REASON=LOCAL_CHECKOUT_UNCONFIRMED", self.output.getvalue())
                self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())

    def test_transient_ssh_read_failure_can_recover_without_any_start_write(self):
        available = {**self.info, "state": "Available"}
        self.probe.side_effect = [None, None, self.checkout]
        output = self.start(reads=[available, available, available])
        self.assertEqual(self.probe.call_count, 3)
        self.assertEqual(self.writes, [])
        self.assertIn("TURBO_LOCAL_STARTUP_VERIFIED", output)
        self.assertIn("TURBO_CODESPACE_AVAILABLE", output)

    def test_provider_identity_change_during_local_probe_is_refused(self):
        available = {**self.info, "state": "Available"}
        wrong = {**available, "id": 82}
        with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
            self.start(reads=[available, wrong])
        self.probe.assert_called_once_with(MACHINE)
        self.assertEqual(self.writes, [])
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", self.output.getvalue())

    def test_failed_actual_checkout_never_requests_oidc_or_agent_grant(self):
        self.info["git_status"].update(ref="HEAD", ahead=0, behind=0)
        available = {**self.info, "state": "Available"}
        self.reads = copy.deepcopy([self.info, self.info, available, available])
        self.checkout["files"]["Tools/Turbo/ensure_agent.sh"]["sha256"] = "0" * 64
        with patch.object(bootstrap, "identities", return_value=(TX, True, "1" * 64,
                 "https://aaris-turbo-unity-game-aris.example.workers.dev", "hosting-account")), \
             patch.object(bootstrap, "candidate_selected_host", return_value=self.host), \
             patch.object(bootstrap, "validate_source", return_value=self.runtime), \
             patch.object(bootstrap, "choose_machine", return_value=MACHINE), \
             patch.object(bootstrap, "api", self.reader), patch.object(bootstrap.time, "sleep"), \
             patch.object(bootstrap, "read_startup_checkout", self.probe), \
             patch.object(bootstrap, "request", return_value={"service": "aaris-turbo", "transaction_protocol": 1}) as request, \
             patch.object(bootstrap, "oidc") as oidc, patch.object(bootstrap, "install_and_observe") as install, \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.main()
        self.assertEqual(len(self.writes), 1)
        self.assertEqual(request.call_count, 1)
        self.assertTrue(request.call_args.args[0].endswith("/health"))
        oidc.assert_not_called()
        install.assert_not_called()
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", output.getvalue())
        receipt_line = next(line for line in output.getvalue().splitlines() if line.startswith("TURBO_PRE_AGENT_FAILURE="))
        encoded = receipt_line.split("=", 1)[1]
        receipt = json.loads(base64.urlsafe_b64decode(encoded + "=" * (-len(encoded) % 4)))
        self.assertIs(receipt["agent_prepare_sent"], False)
        self.assertEqual(receipt["machine"], MACHINE)
        self.assertEqual(receipt["start_outcome"], "CONFIRMED")

    def test_already_available_wrong_machine_id_is_not_reported_ready(self):
        self.assert_refused("HOST_IDENTITY_CHANGED", reads=[{**self.info, "state": "Available", "id": 82}])

    def test_identity_change_after_start_never_reports_available(self):
        wrong = {**self.info, "state": "Available", "owner": {"id": 8, "login": "different-owner"}}
        self.reads = copy.deepcopy([self.info, self.info, wrong])
        with patch.object(bootstrap, "api", self.reader), patch.object(bootstrap.time, "sleep"), \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaisesRegex(bootstrap.Failure, "EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.wait_available(MACHINE, TX, self.runtime, self.progress,
                                         selected_host=self.host, expected_host="hosting-account")
        self.assertEqual(len(self.writes), 1)
        self.assertIn("TURBO_STARTUP_REVIEW_REASON=HOST_IDENTITY_CHANGED", output.getvalue())
        self.assertNotIn("TURBO_CODESPACE_AVAILABLE", output.getvalue())

    def test_malformed_history_parent_is_a_safe_review_failure(self):
        with patch.object(bootstrap, "api", return_value={"status": "ahead", "merge_base_commit": [SOURCE]}), \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaisesRegex(bootstrap.Failure, "EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.canonical_ancestor(SOURCE, self.main)
        self.assertIn("TURBO_STARTUP_REVIEW_REASON=STARTUP_HISTORY_UNCONFIRMED", output.getvalue())

    def test_tampered_creation_provenance_is_rejected(self):
        original = copy.deepcopy(self.host)
        for change in ({"version": True}, {"created_codespace": False}, {"selection_id": "unknown"},
                       {"machine": "another-machine"}, {"repository": "someone/Unity-Game-Aris"},
                       {"hosting_user_id": True}, {"hosting_login": "different-owner"},
                       {"create_display_name": "aaris-setup-" + TX[:16]}):
            with self.subTest(change=change):
                self.host = {**original, **change}
                self.assert_refused("SELECTION_IDENTITY_INVALID")

    def test_current_owner_machine_and_canonical_repository_must_match(self):
        original = copy.deepcopy(self.info)
        for change in ({"id": 82}, {"name": "another-machine"},
                       {"owner": {"id": 8, "login": "hosting-account"}},
                       {"owner": {"id": 7, "login": "another-owner"}},
                       {"repository": {"id": 1, "full_name": bootstrap.CANONICAL}},
                       {"repository": {"id": int(bootstrap.REPOSITORY_ID), "full_name": "owner/fork"}}):
            with self.subTest(change=change):
                self.info = {**original, **change}
                self.assert_refused("HOST_IDENTITY_CHANGED")

    def test_missing_or_dirty_metadata_never_means_clean(self):
        original = copy.deepcopy(self.info["git_status"])
        for field, value, reason in (
                ("has_uncommitted_changes", None, "GIT_STATE_UNCONFIRMED"),
                ("has_unpushed_changes", "false", "GIT_STATE_UNCONFIRMED"),
                ("has_uncommitted_changes", True, "LOCAL_CHANGES_PRESENT"),
                ("has_unpushed_changes", True, "LOCAL_CHANGES_PRESENT"),
                ("ahead", None, "GIT_STATE_UNCONFIRMED"), ("behind", True, "GIT_STATE_UNCONFIRMED"),
                ("ahead", 1, "LOCAL_CHANGES_PRESENT"), ("behind", 1001, "STARTUP_HISTORY_UNCONFIRMED")):
            with self.subTest(field=field, value=value):
                self.info["git_status"] = {**original, field: value}
                self.assert_refused(reason)

    def test_unreviewed_full_container_or_branch_is_not_a_path_exception(self):
        self.info["devcontainer_path"] = ".devcontainer/devcontainer.json"
        self.assert_refused("DEVCONTAINER_UNREVIEWED")
        self.info["devcontainer_path"] = bootstrap.DEVCONTAINER
        for ref in ("feature", "refs/tags/main", "main/../feature", None):
            with self.subTest(ref=ref):
                self.info["git_status"]["ref"] = ref
                self.assert_refused("GIT_REF_UNREVIEWED")

    def test_changed_startup_bytes_are_refused(self):
        self.source_changed = True
        self.assert_refused("STARTUP_CONTENT_CHANGED")

    def test_change_then_revert_cannot_hide_an_unreviewed_intermediate_hook(self):
        self.changed_commits.add(self.history[0])
        self.assert_refused("STARTUP_CONTENT_CHANGED")

    def test_merge_restoration_cannot_hide_changed_first_parent(self):
        # C -> D changes ensure_agent; S branches from C unchanged; M merges
        # D and S while restoring S's safe tree. Simplified path history can
        # omit D, but complete compare history must include and reject it.
        unsafe_parent, safe_side, safe_merge = "3" * 40, "4" * 40, self.main
        self.history = [unsafe_parent, safe_side, safe_merge]
        self.changed_commits.add(unsafe_parent)
        self.assert_refused("STARTUP_CONTENT_CHANGED")
        self.assertTrue(any("?ref=" + unsafe_parent in call.args[0] for call in self.reader.call_args_list))

    def test_incomplete_duplicate_or_excessive_history_never_authorizes_start(self):
        self.history_incomplete = True
        self.assert_refused("STARTUP_HISTORY_UNCONFIRMED")
        self.history_incomplete = False
        self.history = ["1" * 40, "1" * 40, self.main]
        self.assert_refused("STARTUP_HISTORY_UNCONFIRMED")
        self.history = [format(index + 1, "040x") for index in range(bootstrap.STARTUP_HISTORY_LIMIT)] + [self.main]
        self.assert_refused("STARTUP_HISTORY_UNCONFIRMED")

    def test_main_or_host_metadata_change_before_start_is_rejected(self):
        self.main_moved = True
        self.assert_refused("PROVIDER_METADATA_CHANGED")
        self.main_moved = False
        latest = copy.deepcopy(self.info)
        latest["git_status"]["has_uncommitted_changes"] = True
        self.assert_refused("PROVIDER_METADATA_CHANGED", reads=[self.info, latest])

    def test_unknown_start_response_is_reconciled_by_reads_without_second_post(self):
        self.post_result = None
        self.start(reads=[self.info, self.info, self.info, {**self.info, "state": "Starting"},
                          {**self.info, "state": "Available"}])
        self.assertEqual(len(self.writes), 1)
        self.assertEqual(self.progress["start_outcome"], "CONFIRMED")

    def test_rejected_start_retains_definite_outcome_and_is_not_resent(self):
        self.post_result = bootstrap.Failure("TURBO_PROVIDER_REQUEST_REJECTED", 403)
        with self.assertRaises(bootstrap.Failure) as caught:
            self.start()
        self.assertEqual(caught.exception.http, 403)
        self.assertEqual(len(self.writes), 1)
        self.assertEqual(self.progress["start_outcome"], "REJECTED")

    def test_available_transition_during_review_does_not_send_start(self):
        self.start(reads=[self.info, {**self.info, "state": "Available"}])
        self.assertEqual(self.writes, [])

    def test_main_passes_private_selection_evidence_to_startup_review(self):
        candidate = {"hosting_token": "fixture-private-host-credential", "agent_token": "1" * 64,
                     "selected_host": self.host}
        with patch.dict(os.environ, {"AARIS_CANDIDATE_CREDENTIAL": json.dumps(candidate)}), \
             patch.object(bootstrap, "identities", return_value=(TX, True, "1" * 64,
                 "https://aaris-turbo-unity-game-aris.example.workers.dev", "hosting-account")), \
             patch.object(bootstrap, "validate_source", return_value=self.runtime), \
             patch.object(bootstrap, "request", return_value={"service": "aaris-turbo", "transaction_protocol": 1}), \
             patch.object(bootstrap, "choose_machine", return_value=MACHINE), \
             patch.object(bootstrap, "wait_available") as wait, \
             patch.object(bootstrap, "oidc", side_effect=bootstrap.Failure("TURBO_OIDC_INVALID")), \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaises(bootstrap.Failure):
                bootstrap.main()
        self.assertEqual(wait.call_args.kwargs["selected_host"], self.host)
        self.assertEqual(wait.call_args.kwargs["expected_host"], "hosting-account")
        self.assertEqual(wait.call_args.args[:3], (MACHINE, TX, self.runtime))
        self.assertNotIn(candidate["hosting_token"], output.getvalue())
        self.assertNotIn(candidate["agent_token"], output.getvalue())


class StartupProbeTransportTests(unittest.TestCase):
    def setUp(self):
        self.proof = {"version": 1, "root": "/workspaces/Unity-Game-Aris", "head": SOURCE,
                      "files": {filename: {"sha256": "d" * 64, "size": 10}
                                for filename in bootstrap.STARTUP_FILES}}

    def test_ssh_runs_only_fixed_isolated_probe_with_no_candidate_credentials(self):
        private = "fixture-private-agent-credential"
        with patch.dict(os.environ, {"AARIS_CANDIDATE_CREDENTIAL": private}), \
             patch.object(bootstrap, "run", return_value=response(value=self.proof)) as runner, \
             contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(bootstrap.read_startup_checkout(MACHINE), self.proof)
        self.assertEqual(runner.call_args.args[0],
                         ["gh", "codespace", "ssh", "-c", MACHINE, "--", "/usr/bin/python3 -I -"])
        self.assertEqual(runner.call_args.kwargs["payload"], (ROOT / "startup_probe.py").read_text())
        self.assertFalse(runner.call_args.kwargs["check"])
        self.assertEqual(runner.call_args.kwargs["timeout"], 45)
        self.assertNotIn(private, runner.call_args.kwargs["payload"])
        self.assertNotIn(private, output.getvalue())

    def test_malformed_or_unbounded_success_output_is_refused_without_echo(self):
        invalid = ["fixture-private-provider-output", "x" * 16385,
                   json.dumps({**self.proof, "version": True}),
                   json.dumps({**self.proof, "root": "/workspaces/unrelated"}),
                   json.dumps({**self.proof, "head": "HEAD"}),
                   json.dumps({**self.proof, "head": SOURCE[:7]}),
                   json.dumps({**self.proof, "files": {}}),
                   json.dumps(self.proof)[:-1] + ',"version":1}']
        bad_size = copy.deepcopy(self.proof)
        bad_size["files"][bootstrap.STARTUP_FILES[0]]["size"] = True
        invalid.append(json.dumps(bad_size))
        for value in invalid:
            with self.subTest(value=value[:80]), \
                 patch.object(bootstrap, "run", return_value=response(value=value)), \
                 contextlib.redirect_stdout(io.StringIO()) as output:
                with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                    bootstrap.read_startup_checkout(MACHINE)
            self.assertIn("TURBO_STARTUP_REVIEW_REASON=LOCAL_CHECKOUT_UNCONFIRMED", output.getvalue())
            self.assertNotIn("fixture-private-provider-output", output.getvalue())

    def test_fixed_probe_error_is_definitive_while_transport_error_is_retryable(self):
        with patch.object(bootstrap, "run", return_value=response(1, "", "fixture-private-ssh-stderr")):
            self.assertIsNone(bootstrap.read_startup_checkout(MACHINE))
        with patch.object(bootstrap, "run", return_value=response(1,
                 {"version": 1, "error": "LOCAL_STARTUP_CONTENT_CHANGED"}, "fixture-private-ssh-stderr")), \
             contextlib.redirect_stdout(io.StringIO()) as output:
            with self.assertRaisesRegex(bootstrap.Failure, "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED"):
                bootstrap.read_startup_checkout(MACHINE)
        self.assertIn("TURBO_STARTUP_REVIEW_REASON=LOCAL_STARTUP_CONTENT_CHANGED", output.getvalue())
        self.assertNotIn("fixture-private-ssh-stderr", output.getvalue())

    def test_malformed_remote_error_is_an_unconfirmed_read_without_traceback(self):
        for error in ([], {}, None, 1):
            with self.subTest(error=error), patch.object(bootstrap, "run",
                    return_value=response(1, {"version": 1, "error": error})):
                self.assertIsNone(bootstrap.read_startup_checkout(MACHINE))


if __name__ == "__main__":
    unittest.main()
