#!/usr/bin/env python3
"""Offline GA regression checks. No Google account, app changes or external network."""
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import pty
import shlex
import subprocess as sp
import sys
import tempfile
import termios
import unittest
from unittest.mock import patch, Mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import ga
import termux_ga as phone
from switch_controller import Controller, SetupError

HIGH = "gemini-4-neon-xhigh"
OTHER = "gemini-4-argon-high"
MODELS = f"  {OTHER}  Argon\n{HIGH}   Neon\n{HIGH}  Neon\n"
BUG = dict(title="Invalid access", line=2, severity="HIGH", problem="Empty array throws",
           cause="Missing guard", fix="Guard before indexing", test="Pass an empty array")


def reply(findings):
    return json.dumps(dict(status="SUCCESS", response=json.dumps(dict(findings=findings)))).encode()


class Cases(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.addCleanup(os.chdir, Path.cwd())
        self.addCleanup(os.umask, os.umask(0o077))
        old = ga.BASE
        self.addCleanup(setattr, ga, "BASE", old)
        ga.BASE = self.root/"private"
        ga.init()

    def test_exact_model_choice_only(self):
        ids = ga.model_ids(MODELS+"gemini-pro-orchestrator-neon multi\nother-model stuff\n")
        self.assertEqual(ids, [HIGH, OTHER])
        for choice in ("1", "best", HIGH):
            self.assertEqual(ga.select(ids, choice), HIGH)
        self.assertEqual(ga.select(ids, "2"), OTHER)
        for bad in ("", "-1", "0", "3", "neon", "--model", HIGH+";id", "gemini-random"):
            with self.assertRaises(ga.GAError):
                ga.select(ids, bad)

    def test_no_selection_or_auth_means_no_start(self):
        with patch.object(ga, "install"), patch.object(ga, "start") as start, \
                patch.object(ga, "signed_in", return_value=False) as signed, \
                patch.object(ga, "cli", return_value=MODELS) as cli, \
                patch.object(sys.stdin, "isatty", return_value=False), contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaisesRegex(ga.GAError, "LOGIN_REQUIRED"):
                ga.command([])
            cli.assert_not_called()
            signed.return_value = True
            ga.command([])
            ga.command(["models"])
            start.assert_not_called()
            cli.return_value = OTHER
            with self.assertRaisesRegex(ga.GAError, "MENU_CHANGED"):
                ga.command(["use", "1"])
            start.assert_not_called()
            ga.command(["use", OTHER])
            start.assert_called_once_with(OTHER)

    def test_ssh_login_then_picker(self):
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        self.addCleanup(os.close, slave)
        initial = termios.tcgetattr(slave)
        def auth(*args, **kwargs):
            if args[0] == "login":
                self.assertFalse(termios.tcgetattr(slave)[3] & termios.ECHO)
            return MODELS
        with patch.object(ga, "install"), patch.object(ga, "start") as start, \
                patch.object(ga, "signed_in", side_effect=[False, True]), \
                patch.object(ga, "cli", side_effect=auth) as cli, patch.object(sys.stdin, "fileno", return_value=slave), \
                patch.object(sys.stdin, "isatty", return_value=True), patch("builtins.input", return_value="2"), \
                contextlib.redirect_stdout(io.StringIO()):
            ga.command([])
            self.assertEqual(termios.tcgetattr(slave), initial)
            cli.assert_any_call("login", "--no-browser", interactive=True)
            start.assert_called_once_with(OTHER)
            cli.side_effect = ga.GAError("GA_CLI_FAILED")
            with self.assertRaises(ga.GAError):
                ga.login()
            self.assertEqual(termios.tcgetattr(slave), initial)

    def test_android_login_relay(self):
        header = b"Open this URL in a browser to sign in with Google:\r\n\r\n"
        url = ("https://accounts.google.com/o/oauth2/auth?access_type=offline&client_id=1-fake.apps.googleusercontent.com"
               "&code_challenge=" + "f"*43 + "&code_challenge_method=S256&prompt=consent"
               "&redirect_uri=https%3A%2F%2Fantigravity.google%2Foauth-callback&response_type=code"
               "&scope=https%3A%2F%2Fwww.googleapis.com%2Fauth%2Fflexible-api&state=synthetic-fixture")
        body = header + url.encode() + b"\r\n\r\nPaste the authorization code > "
        stream = Mock()
        stream.read1.side_effect = [body[:10], body[10:150], body[150:-5], body[-5:], body, b""]
        terminal = io.BytesIO()
        with patch.object(phone, "phone_action", return_value=True) as run:
            phone.relay(stream, terminal)
            self.assertEqual(terminal.getvalue(), body*2)
            self.assertEqual(run.call_count, 2)
            run.assert_any_call("termux-clipboard-set", data=url.encode())
            run.assert_any_call("termux-open-url", url)
        for bad in (url.replace("google.com", "google.com.evil"), url.replace("S256", "plain"),
                    url.replace("antigravity.google", "example.org"), url + "&code=reply",
                    url + "&state=duplicate", url + "#fragment", url.replace("https:", "http:"),
                    url.replace("accounts.google.com", "accounts.google.com@evil.org")):
            self.assertFalse(phone.google_login(bad))
        with patch.object(phone, "open_login") as send:
            for data in (url.encode(), b"Model number / exact ID > "+body[:10], header + url.encode()):
                phone.relay(io.BytesIO(data), io.BytesIO())
            send.assert_not_called()

    def test_policy_and_fresh_context(self):
        with patch.dict(os.environ, GEMINI_API_KEY="no", GOOGLE_API_KEY="no", VERTEX_API_KEY="no",
                        GITHUB_TOKEN="no", GH_TOKEN="no", GOOGLE_APPLICATION_CREDENTIALS="no"), \
                patch.object(ga.sp, "Popen") as popen:
            child = popen.return_value.__enter__.return_value
            child.communicate.return_value = (reply([BUG]), b"")
            child.returncode = 0
            self.assertEqual(ga.ask(HIGH, "only data", 1, 2), [BUG])
            args, options = popen.call_args
            args = args[0]
            self.assertEqual(args[args.index("--model")+1], HIGH)
            self.assertEqual(args[args.index("--mode")+1], "default")
            self.assertNotIn("--continue", args)
            self.assertNotIn("--dangerously-skip-permissions", args)
            self.assertIn("--no-server", args)
            self.assertIs(options["preexec_fn"], ga.isolate)
            self.assertNotIn("no", options["env"].values())
            policy = json.loads(args[args.index("--settings")+1])
            self.assertFalse(policy["useG1Credits"])
            self.assertEqual(policy["modelProvider"], "")
            self.assertEqual(policy["toolPermission"], "strict")
            for action in ("command", "read_file", "write_file", "read_url", "execute_url", "mcp"):
                self.assertIn(action+"(*)", policy["permissions"]["deny"])

    def test_errors_never_become_clean(self):
        for code, data, err in [(0, b"", b""), (0, b"NO_BUGS_FOUND", b""),
                                (0, b'{"status":"WAITING"}', b""), (1, reply([]), b"failure"),
                                (0, reply([]), b"tool permission denied"), (0, reply([dict(BUG, line=5)]), b""),
                                (0, reply([dict(BUG, title="\x1b[31m")]), b"")]:
            with self.assertRaises(ga.GAError):
                ga.result(code, data, err, 1, 3)
        self.assertEqual(ga.result(0, reply([]), b"", 1, 3), [])
        for rc, err, reason in [(1, b"RESOURCE_EXHAUSTED", "QUOTA_WAIT"), (3, b"", "QUOTA_WAIT"),
                                (1, b"authentication required", "LOGIN_REQUIRED"),
                                (1, b"invalid model selection", "MODEL_UNAVAILABLE")]:
            with self.assertRaisesRegex(ga.GAError, reason):
                ga.result(rc, b"", err, 1, 2)

    def test_git_does_not_read_worktree_or_move_head(self):
        repo = self.root/"project"
        repo.mkdir()
        def git(*args):
            return sp.check_output(["git", "-C", repo, *args], stderr=sp.DEVNULL)
        git("init", "-b", "main")
        (repo/"File.cs").write_text("first\nbug\n")
        (repo/".env").write_text("not source")
        (repo/"link.cs").symlink_to(".env")
        git("add", "File.cs", ".env", "link.cs")
        git("-c", "user.name=fixture", "-c", "user.email=a@invalid", "commit", "-m", "seed")
        (repo/"File.cs").write_text("unstaged")
        (repo/"other.cs").write_text("untracked")
        before = git("status", "--porcelain")
        with patch.object(ga, "SOURCE", str(repo)):
            head, files = ga.sources()
            self.assertEqual(ga.sources(head), (head, None))
            self.assertEqual(list(files), ["File.cs"])
            state = {"model": HIGH}
            ga.reconcile(state, head, files)
            with patch.object(ga, "ask", return_value=[BUG]) as ask:
                for _ in range(3):
                    ga.audit(state, ga.next_file(state, 0))
                self.assertEqual(len({call.args[1] for call in ask.call_args_list}), 3)
                self.assertIn("2 bug", ask.call_args.args[1])
                self.assertNotIn("unstaged", ask.call_args.args[1])
            ga.report(state)
            self.assertIsNone(ga.next_file(state, 0))
            report = ga.BASE/"audit_reports/BUG_REPORT.md"
            self.assertIn("File.cs L2", report.read_text())
            self.assertEqual(report.stat().st_mode & 0o777, 0o600)
            self.assertEqual(git("status", "--porcelain"), before)
            self.assertEqual((repo/"File.cs").read_text(), "unstaged")
            self.assertEqual(git("rev-parse", "HEAD").decode().strip(), head)
            self.assertEqual(ga.git("remote"), b"")

    def test_reaudit_change_delete_and_retry(self):
        state = {"model": HIGH}
        ga.reconcile(state, "one", {"a.cs": ("1", 18), "b.cs": ("2", 3), "c.cs": ("3", 10)})
        for entry in state["files"].values():
            entry["passes"] = [[BUG], [], []]
        ga.reconcile(state, "two", {"a.cs": ("4", 5), "b.cs": ("2", 3)})
        self.assertEqual(ga.next_file(state, 20), "a.cs")
        self.assertEqual(list(ga.items(state)), [("b.cs", 1, BUG)])
        state["files"]["a.cs"]["retry"] = 100
        self.assertIsNone(ga.next_file(state, 35))
        self.assertEqual(ga.next_file(state, 100), "a.cs")

    def test_chunk_boundaries_and_atomic_progress(self):
        state = {"model": HIGH}
        ga.reconcile(state, "one", {"a.cs": ("1", 20)})
        entry = state["files"]["a.cs"]
        with patch.object(ga, "git", return_value=b"line1\nline2\nline3\n"), \
                patch.object(ga, "MAX_CHARS", 10), patch.object(ga, "ask", side_effect=[[], ga.GAError("QUOTA_WAIT"), [], []]) as ask:
            ga.audit(state, "a.cs")
            with self.assertRaises(ga.GAError):
                ga.audit(state, "a.cs")
            self.assertEqual((entry["offset"], entry["passes"]), (6, []))
            ga.audit(state, "a.cs")
            ga.audit(state, "a.cs")
            self.assertEqual(ask.call_args_list[1], ask.call_args_list[2])
            self.assertEqual((entry["offset"], entry["passes"]), (0, [[]]))
        for source in ["😀"*60000, "\n"*40000, "x\n"*50000]:
            pos = 0
            while pos < len(source):
                end, _, _, text = ga.part(source, pos)
                self.assertGreater(end, pos)
                self.assertLess(len(text.encode()), 92000)
                pos = end
            self.assertEqual(pos, len(source))

    def test_quota_and_resume(self):
        with patch.object(ga, "sources", return_value=("a", {"a.cs": ("1", 10)})), \
                patch.object(ga, "git", return_value=b"line 1\nline 2\n"), \
                patch.object(ga, "pause", side_effect=lambda _: (ga.BASE/"stop").touch()), \
                patch.object(ga, "ask", side_effect=ga.GAError("QUOTA_WAIT")) as ask:
            ga.worker(HIGH)
            state = ga.read("state.json")
            self.assertGreater(state["quota_until"], ga.time.time())
            self.assertFalse(state["files"]["a.cs"]["passes"])
            (ga.BASE/"stop").unlink()
            ga.worker(HIGH)
            self.assertEqual(ask.call_count, 1)

    def test_detached_lifecycle_with_simulated_model(self):
        # Real worker processes and Git. The child fixture never invokes agy.
        source = self.root/"fixture"
        source.mkdir()
        def git(*args):
            return sp.check_output(["git", "-C", source, *args])
        git("init", "-b", "main")
        (source/"Foo.cs").write_text("public class Foo {}\n")
        git("add", "Foo.cs")
        git("-c", "user.name=fixture", "-c", "user.email=test@invalid", "commit", "-m", "seed")
        (source/"Foo.cs").write_text("local change\n")
        runner = self.root/"fixture.py"
        runner.write_text(f"""
import sys
from pathlib import Path
sys.path.insert(0, {str(Path(ga.__file__).resolve().parent)!r})
import ga
ga.__file__ = __file__
home = Path(__file__).resolve().parent
ga.BASE = home/"private"
ga.SOURCE = str(home/"fixture")
ga.install = lambda: None
ga.signed_in = lambda: True
ga.cli = lambda *args: {MODELS!r}
ga.ask = lambda *args: [{dict(BUG, line=1)!r}]
real_worker = ga.worker
def simulate_crash(model):
    if not (home/"crashed").exists():
        (home/"crashed").touch()
        ga.os._exit(1)
    real_worker(model)
ga.worker = simulate_crash
pause = ga.pause
ga.pause = lambda seconds: pause(min(seconds, 0.1))
ga.main(sys.argv[1:])
""")
        def run(*args):
            return sp.check_output([sys.executable, "-I", runner, *args], timeout=15).decode()
        try:
            self.assertEqual(run("recover"), "")
            run("models")
            self.assertIn(HIGH, run("use", "1"))
            for _ in range(30):
                status = json.loads(run("status"))
                if status["last"].get("passes_done") == 3:
                    break
                ga.time.sleep(0.1)
            self.assertEqual(status["selected"], HIGH)
            self.assertTrue(status["running"])
            self.assertTrue(status["supervised"])
            self.assertTrue((self.root/"crashed").exists())
            self.assertEqual(status["last"]["passes_done"], 3)
            self.assertIn("GA_ALREADY_RUNNING", run("best"))
            self.assertIn("Foo.cs L1", run("report"))
            self.assertIn("GA_STOPPED", run("stop"))
            self.assertEqual(run("recover"), "")
            self.assertFalse(json.loads(run("status"))["running"])
            self.assertFalse(json.loads(run("status"))["supervised"])
            (ga.BASE/"stop").unlink()
            ga.status({"model": HIGH}, "LOGIN_REQUIRED")
            self.assertEqual(run("recover"), "")
            ga.status({"model": HIGH}, "AUDITING")
            self.assertIn(HIGH, run("recover"))
            self.assertIn("GA_STOPPED", run("stop"))
            self.assertIn(HIGH, run("resume"))
            self.assertEqual(json.loads(run("status"))["last"]["passes_done"], 3)
            self.assertEqual((source/"Foo.cs").read_text(), "local change\n")
        finally:
            run("stop")

    def test_single_worker(self):
        fd = ga.lock("worker.lock")
        try:
            self.assertTrue(ga.running())
            self.assertIsNone(ga.lock("worker.lock"))
        finally:
            os.close(fd)
        self.assertFalse(ga.running())

    def test_supervise_an_existing_worker_without_restarting(self):
        fd = ga.lock("worker.lock")
        self.addCleanup(os.close, fd)
        ga.save("selected.json", HIGH)
        ga.status({"model": HIGH}, "AUDITING")
        with patch.object(ga, "launch") as launch, \
                patch.object(ga, "pause", side_effect=lambda _: (ga.BASE/"stop").touch()):
            ga.supervise(HIGH)
            launch.assert_not_called()
        self.assertTrue(ga.running())

    def test_no_recover_on_selection_change(self):
        c = Controller(base=self.root/"phone")
        c.config["codespace_selected"] = "b"*32
        with patch.object(phone, "Controller", return_value=c), patch.object(phone, "connect") as run, \
                patch.object(phone, "selected", return_value={"id": "c"*32}) as select_host:
            self.assertEqual(phone.main(["recover"]), 0)
            phone.atomic_json(c.base/"ga-selection.json", "a"*32)
            self.assertEqual(phone.main(["recover"]), 0)
            select_host.assert_not_called()
            phone.atomic_json(c.base/"ga-selection.json", "b"*32)
            self.assertEqual(phone.main(["recover"]), 0)
            select_host.assert_called_once()
            run.assert_not_called()

    def test_phone_refuses_command_or_auth_data(self):
        for args in (["finish", "code"], ["code"], ["use", "1;ls"], ["start", "extra"], ["use", "-p"]):
            with self.assertRaises(SetupError):
                phone.validate(args)

    def test_phone_verifies_saved_one_host(self):
        c = Controller(base=self.root/"phone")
        self.addCleanup(c.close)
        profile = str(c.selection_path("a"*32).parent/"github-staging")
        chosen = dict(id="a"*32, hosting_user_id=9, hosting_login="user", hosting_profile=profile,
                      machine="example-host", machine_id=11, machine_repository=phone.DEFAULT_MAIN.repository)
        c.read_codespace_selection = Mock(return_value=chosen)
        c.active_terminal_operation = Mock(return_value={**chosen, "command": "codespace"})
        c.github_user = Mock(return_value={"login": "user", "id": 9})
        c.gh_json = Mock(return_value=dict(name="example-host", id=11, state="Available",
                         owner=dict(login="user", id=9), repository=dict(id=phone.DEFAULT_MAIN.repository_id,
                         full_name=phone.DEFAULT_MAIN.repository)))
        self.assertEqual(phone.selected(c, True), chosen)
        c.gh_json.assert_called_once_with(["api", "user/codespaces/example-host"], profile, transport_limit=25)
        c.lock.close()
        c.gh_json.return_value["id"] = 13
        with self.assertRaisesRegex(SetupError, "MACHINE_ID_MISMATCH"):
            phone.selected(c, True)
        c.lock.close()
        c.github_user.return_value["id"] = 10
        with self.assertRaisesRegex(SetupError, "ACCOUNT_CHANGED"):
            phone.selected(c, True)

    def test_existing_host_can_be_linked_to_verified_fork(self):
        c = Controller(base=self.root/"phone")
        self.addCleanup(c.close)
        chosen = dict(id="a"*32, hosting_user_id=9, hosting_login="user", hosting_profile="saved-host",
                      machine="original-host", machine_id=11, machine_repository=phone.DEFAULT_MAIN.repository)
        c.read_codespace_selection = Mock(return_value=chosen)
        c.active_terminal_operation = Mock(return_value={**chosen, "command": "codespace"})
        c.github_user = Mock(return_value={"login": "user", "id": 9})
        host = dict(name="original-host", id=11, state="Available", owner=dict(login="user", id=9),
                    repository=dict(id=99, full_name="user/Unity-Game-Aris"))
        fork = dict(fork=True, id=99, owner=dict(id=9), parent=dict(id=phone.DEFAULT_MAIN.repository_id))
        def api(args, profile, transport_limit):
            self.assertEqual(profile, "saved-host")
            self.assertEqual(args[0], "api")
            return {"user/codespaces/original-host": host, "repos/user/Unity-Game-Aris": fork}[args[1]]
        c.gh_json = Mock(side_effect=api)
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertIs(phone.selected(c, True), chosen)
        self.assertEqual(c.gh_json.call_count, 2)
        self.assertEqual(chosen["machine_repository"], phone.DEFAULT_MAIN.repository)
        for change in ({"fork": False}, {"owner": {"id": 10}}, {"parent": {"id": 888}}, {"id": 77}):
            c.lock.close()
            with patch.dict(fork, change), self.assertRaisesRegex(SetupError, "ANCESTRY_UNVERIFIED"):
                phone.selected(c, True)
        for change, failure in (({"name": "other-host"}, "NAME_MISMATCH"), ({"id": 12}, "ID_MISMATCH"),
                                ({"repository": dict(id=99, full_name="other/Unity-Game-Aris")}, "REPOSITORY_MISMATCH"),
                                ({"owner": dict(login="user", id=123)}, "OWNER_OR_IDENTITY")):
            c.lock.close()
            c.gh_json.reset_mock()
            with patch.dict(host, change), self.assertRaisesRegex(SetupError, failure):
                phone.selected(c, True)
            self.assertEqual(c.gh_json.call_count, 1)

    def test_private_transfer_and_ssh(self):
        c = Mock()
        chosen = dict(machine="example-host", hosting_profile="host-profile")
        def upload(ssh, profile, data, transport_limit):
            self.assertEqual(profile, "host-profile")
            self.assertEqual(ssh[:5], ["codespace", "ssh", "-c", "example-host", "--"])
            args = shlex.split(ssh[-1])
            self.assertEqual(args[-1], hashlib.sha256(data).hexdigest())
            self.assertEqual(data, Path(ga.__file__).read_bytes())
            return 0, args[-1]
        c.gh.side_effect = upload
        c.profile_env.return_value = {"GH_CONFIG_DIR": "host-profile"}
        with patch.object(phone.subprocess, "call", return_value=0) as run:
            self.assertEqual(phone.connect(c, chosen, ["use", HIGH]), 0)
            ssh = run.call_args.args[0]
            self.assertEqual(ssh[:7], ["gh", "codespace", "ssh", "-c", "example-host", "--", "-tt"])
            self.assertEqual(shlex.split(ssh[-1])[-2:], ["use", HIGH])
            self.assertNotIn("TOKEN", repr(run.call_args.kwargs["env"]))


if __name__ == "__main__":
    unittest.main()
