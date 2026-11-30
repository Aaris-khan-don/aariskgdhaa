#!/usr/bin/env python3
"""Offline power/resume checks; only disposable fixture files are written."""
import contextlib
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import types
import unittest
from unittest.mock import patch
import resume_agent as remote_resume
import power_control as power
from power_control import (
    APIError, BROKER_RE, MINIMAL, REPO, REPO_ID, OWNER_ID, Refusal, MAX_START_ATTEMPTS,
    control, digest, parse_event, resume_agent,
)

BROKER = "https://aaris-turbo-unity-game-aris.example.workers.dev"
MACHINE = "aaris-setup-fake-12345"
HOST = {"id": 9, "login": "test-host"}


class Fake:
    def __init__(self, state="Shutdown", path=MINIMAL):
        self.info = {
            "id": 7, "name": MACHINE, "state": state, "owner": HOST.copy(),
            "repository": {"id": REPO_ID, "full_name": REPO},
            "devcontainer_path": path,
        }
        self.writes = []
        self.lost_reply = False
        self.rejection = None
        self.change_after_write = True

    def __call__(self, path, method="GET", *, timeout=10):
        if path == "/user":
            return HOST.copy()
        if path.startswith("/user/codespaces?"):
            return {"codespaces": [dict(self.info)]}
        if path == "/user/codespaces/" + MACHINE:
            return dict(self.info)
        if method == "POST" and path in {
            "/user/codespaces/" + MACHINE + "/start",
            "/user/codespaces/" + MACHINE + "/stop",
        }:
            self.writes.append(path)
            if self.rejection:
                raise APIError(self.rejection)
            if self.change_after_write:
                self.info["state"] = "Available" if path.endswith("/start") else "Shutdown"
            if self.lost_reply:
                raise APIError()
            return {}
        raise AssertionError((path, method))


class Clock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


def run(fake, action, **kwargs):
    clock = Clock()
    result = control(fake, action, digest(MACHINE), idle_check=kwargs.pop("idle_check", lambda _, **__: True),
                     sleep=clock.sleep, clock=clock, broker=kwargs.pop("broker", BROKER),
                     resume_check=kwargs.pop("resume_check", lambda *_, **__: "AGENT_PROCESS_STARTED"), **kwargs)
    if result.agent not in {"NOT_REQUESTED", "AGENT_PROCESS_STARTED", "AGENT_ALREADY_RUNNING"}:
        raise Refusal(result.agent, result.agent_state)
    return (result.agent if action == "resume" else result.provider), result.state


def event(title="AARIS POWER STATUS", body=None):
    return {"action": "opened", "repository": {"id": REPO_ID, "full_name": REPO},
            "sender": {"id": OWNER_ID}, "issue": {"title": title,
            "user": {"id": OWNER_ID},
            "body": body if body is not None else "v1 " + digest(BROKER) + " " + digest(MACHINE)}}


class TestPower(unittest.TestCase):
    def test_owner_and_broker(self):
        self.assertTrue(BROKER_RE.fullmatch(BROKER))
        self.assertEqual(parse_event(event(), BROKER), ("status", digest(MACHINE)))
        for field in ("sender", "repository"):
            e = event()
            e[field]["id"] = 2
            with self.assertRaises(Refusal):
                parse_event(e, BROKER)
        with self.assertRaises(Refusal):
            parse_event(event(body="v1 secret-not-allowed"), BROKER)
        with self.assertRaisesRegex(Refusal, "BROKER_CHANGED"):
            parse_event(event(), BROKER.replace(".example.", ".other."))
        with self.assertRaisesRegex(Refusal, "BROKER_NOT_PUBLISHED"):
            parse_event(event(), "")

    def test_status_does_not_start(self):
        fake = Fake()
        self.assertEqual(run(fake, "status"), ("STATUS", "Shutdown"))
        self.assertFalse(fake.writes)

    def test_start_exact_once(self):
        fake = Fake()
        self.assertEqual(run(fake, "start"), ("CONFIRMED", "Available"))
        self.assertEqual(len(fake.writes), 1)
        self.assertEqual(run(fake, "start"), ("ALREADY_IN_STATE", "Available"))
        self.assertEqual(len(fake.writes), 1)

    def test_stop_guard_and_idempotence(self):
        fake = Fake("Available")
        with self.assertRaisesRegex(Refusal, "STOP_IDLE_NOT_CONFIRMED"):
            run(fake, "stop", idle_check=lambda _, **__: False)
        self.assertFalse(fake.writes)
        self.assertEqual(run(fake, "stop"), ("CONFIRMED", "Shutdown"))
        self.assertEqual(run(fake, "stop"), ("ALREADY_IN_STATE", "Shutdown"))
        self.assertEqual(len(fake.writes), 1)

    def test_wrong_selector_and_owner(self):
        fake = Fake()
        with self.assertRaisesRegex(Refusal, "EXACT_MACHINE_NOT_FOUND"):
            control(fake, "start", digest("different-machine"))
        fake.info["owner"] = {"id": 10, "login": "other"}
        with self.assertRaisesRegex(Refusal, "MACHINE_IDENTITY_CHANGED"):
            run(fake, "start")
        self.assertFalse(fake.writes)

    def test_unreviewed_startup(self):
        fake = Fake(path=".devcontainer/legacy.json")
        with self.assertRaisesRegex(Refusal, "STARTUP_REVIEW_REQUIRED"):
            run(fake, "start")
        self.assertFalse(fake.writes)

    def test_lost_reply_read_reconciliation_no_repeat(self):
        fake = Fake()
        fake.lost_reply = True
        self.assertEqual(run(fake, "start"), ("CONFIRMED", "Available"))
        self.assertEqual(len(fake.writes), 1)
        fake = Fake()
        fake.lost_reply = True
        fake.change_after_write = False
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            run(fake, "start")
        self.assertEqual(len(fake.writes), 1)

    def test_quota_and_transition(self):
        fake = Fake()
        fake.rejection = 402
        with self.assertRaisesRegex(Refusal, "QUOTA_OR_BILLING_BLOCKED"):
            run(fake, "start")
        self.assertEqual(len(fake.writes), 1)
        fake = Fake("Starting")
        with self.assertRaisesRegex(Refusal, "DEADLINE_EXCEEDED"):
            run(fake, "start")
        self.assertFalse(fake.writes)

    def test_resume_reuses_owner_selector_checks(self):
        self.assertEqual(parse_event(event("AARIS POWER RESUME"), BROKER), ("resume", digest(MACHINE)))
        for mutate in (
            lambda e: e["issue"]["user"].update(id=1),
            lambda e: e["sender"].update(id=1),
            lambda e: e["repository"].update(full_name="other/repo"),
            lambda e: e["issue"].update(pull_request={"url": "fake"}),
            lambda e: e.update(action="edited"),
            lambda e: e["issue"].update(body=e["issue"]["body"] + "\nrun arbitrary-command"),
        ):
            request = event("AARIS POWER RESUME")
            mutate(request)
            with self.subTest(request=request), self.assertRaises(Refusal):
                parse_event(request, BROKER)

    def test_resume_has_no_lifecycle_write(self):
        fake = Fake("Available")
        calls = []
        result = run(fake, "resume", broker=BROKER,
                     resume_check=lambda name, broker, **_: calls.append((name, broker)) or "AGENT_PROCESS_STARTED")
        self.assertEqual(result, ("AGENT_PROCESS_STARTED", "Available"))
        self.assertEqual(calls, [(MACHINE, BROKER)])
        self.assertFalse(fake.writes)

    def test_resume_refuses_stopped_transitions_unknown_and_legacy(self):
        for state in ("Shutdown", "Stopped", "Starting", "ShuttingDown", "Provisioning", "Queued", "Mystery"):
            fake = Fake(state)
            with self.subTest(state=state), self.assertRaises(Refusal):
                run(fake, "resume", broker=BROKER, resume_check=lambda *_: self.fail("SSH called"))
            self.assertFalse(fake.writes)
        fake = Fake("Available", path=".devcontainer/legacy.json")
        with self.assertRaisesRegex(Refusal, "STARTUP_REVIEW_REQUIRED"):
            run(fake, "resume", broker=BROKER, resume_check=lambda *_: self.fail("SSH called"))

    def test_resume_rechecks_machine_and_config(self):
        class Changing(Fake):
            reads = 0
            change = None

            def __call__(self, path, method="GET", *, timeout=10):
                if path == "/user/codespaces/" + MACHINE:
                    self.reads += 1
                    if self.reads == 2:
                        self.info.update(self.change)
                return super().__call__(path, method, timeout=timeout)

        for change in ({"id": 8}, {"state": "ShuttingDown"}, {"devcontainer_path": "unknown"}):
            fake = Changing("Available")
            fake.change = change
            with self.subTest(change=change), self.assertRaises(Refusal):
                run(fake, "resume", broker=BROKER, resume_check=lambda *_: self.fail("SSH called"))
            self.assertFalse(fake.writes)

    def test_ssh_fixed_markers_no_raw_diagnostics(self):
        def invoke(stdout_text, returncode=0):
            def ssh(argv, **kwargs):
                self.assertEqual(argv, ["gh", "codespace", "ssh", "-c", MACHINE, "--", "python3 -I -"])
                self.assertEqual(kwargs["timeout"], 65)
                self.assertIn(b"installer_sha256", kwargs["input"])
                kwargs["stdout"].write(stdout_text.encode())
                kwargs["stderr"].write(b"private-hosting-secret provider diagnostics")
                return types.SimpleNamespace(returncode=returncode)
            return patch("power_control.subprocess.run", side_effect=ssh)

        with invoke("AARIS_POWER_AGENT_PROCESS_STARTED\n"):
            self.assertEqual(resume_agent(MACHINE, BROKER), "AGENT_PROCESS_STARTED")
        for stdout_text, returncode in (
            ("", 0), ("private-agent-token\n", 0),
            ("AARIS_POWER_AGENT_PROCESS_STARTED\n", 1),
            ("AARIS_POWER_AGENT_PROCESS_STARTED\nAARIS_POWER_AGENT_ALREADY_RUNNING\n", 0),
            ("TURBO_SESSION_EXPIRED_REBOOTSTRAP_REQUIRED\n", 0),
            ("AARIS_POWER_AGENT_SESSION_EXPIRED\n", 0),
        ):
            output = io.StringIO()
            with self.subTest(stdout_text=stdout_text), invoke(stdout_text, returncode), \
                    contextlib.redirect_stdout(output), contextlib.redirect_stderr(output), self.assertRaises(Refusal) as caught:
                resume_agent(MACHINE, BROKER)
            self.assertEqual(output.getvalue(), "")
            self.assertNotIn("private", str(caught.exception))
        with patch("power_control.subprocess.run", side_effect=subprocess.TimeoutExpired("private", 65)), \
                self.assertRaisesRegex(Refusal, "AGENT_RESUME_OUTCOME_PENDING"):
            resume_agent(MACHINE, BROKER)


class Scripted(Fake):
    """Provider responses with an injected monotonic clock, never real waits."""
    def __init__(self, clock, state="Available", stop=(None, ("ShuttingDown",)), starts=None, cost=0):
        super().__init__(state)
        self.clock, self.stop_script = clock, stop
        self.start_scripts = list(starts or [(None, ("Starting", "Available"))])
        self.read_queue, self.calls = [], []
        self.cost = cost

    def __call__(self, path, method="GET", *, timeout=10):
        self.calls.append((path, method, timeout, self.clock()))
        self.clock.sleep(min(self.cost, timeout))
        if self.cost > timeout:
            raise APIError()
        if method == "POST":
            self.writes.append(path)
            error, states = self.stop_script if path.endswith("/stop") else self.start_scripts.pop(0)
            self.read_queue = list(states)
            if error is not None:
                raise APIError(error)
            return {}
        if path == "/user/codespaces/" + MACHINE and self.read_queue:
            value = self.read_queue.pop(0)
            if callable(value):
                value = value(self)
            if isinstance(value, Exception):
                raise value
            self.info.update(value if isinstance(value, dict) else {"state": value})
        return super().__call__(path, method, timeout=timeout)


class TestRestart(unittest.TestCase):
    def invoke(self, fake, action="restart", **kwargs):
        return control(fake, action, digest(MACHINE), clock=fake.clock, sleep=fake.clock.sleep,
                       broker=BROKER, idle_check=kwargs.pop("idle_check", lambda *_, **__: True),
                       resume_check=kwargs.pop("resume_check", lambda *_, **__: "AGENT_PROCESS_STARTED"), **kwargs)

    def test_restart_acknowledges_stop_and_starts_without_waiting_for_shutdown(self):
        clock = Clock()
        fake = Scripted(clock, stop=(None, ("Available", "ShuttingDown")))
        phases = []
        result = self.invoke(fake, progress=lambda phase, state: phases.append((phase, state)))
        self.assertEqual((result.provider, result.state, result.agent),
                         ("RESTART_CONFIRMED", "Available", "AGENT_PROCESS_STARTED"))
        self.assertEqual([p.rsplit("/", 1)[1] for p in fake.writes], ["stop", "start"])
        self.assertIn(("STOP_ACKNOWLEDGED", "ShuttingDown"), phases)
        self.assertIn(("START_REQUESTED", "ShuttingDown"), phases)
        self.assertLess(clock(), 10)
        self.assertEqual(sum(path == "/user" for path, *_ in fake.calls), 1)
        self.assertEqual(sum(path.startswith("/user/codespaces?") for path, *_ in fake.calls), 1)

    def test_stop_returns_acknowledgement_promptly(self):
        fake = Scripted(Clock())
        result = self.invoke(fake, "stop", resume_check=lambda *_, **__: self.fail("RESUME called"))
        self.assertEqual((result.provider, result.state), ("STOP_ACKNOWLEDGED", "ShuttingDown"))
        self.assertEqual(len(fake.writes), 1)
        self.assertLess(fake.clock(), 2)

    def test_lost_stop_response_never_replays_or_accepts_old_available(self):
        fake = Scripted(Clock(), stop=(0, ("Available",)))
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            self.invoke(fake, resume_check=lambda *_, **__: self.fail("RESUME called"))
        self.assertEqual(fake.writes, ["/user/codespaces/" + MACHINE + "/stop"])
        self.assertEqual(fake.clock(), 180)
        fake = Scripted(Clock(), stop=(0, ("ShuttingDown",)))
        self.assertEqual(self.invoke(fake).provider, "RESTART_CONFIRMED")
        self.assertEqual(len(fake.writes), 2)

    def test_definite_conflict_retries_after_fresh_state(self):
        fake = Scripted(Clock(), starts=[(409, ("Available", "ShuttingDown", "Shutdown")), (None, ("Available",))])
        phases = []
        result = self.invoke(fake, progress=lambda phase, state: phases.append((phase, state)))
        self.assertEqual(result.provider, "RESTART_CONFIRMED")
        self.assertEqual([p.rsplit("/", 1)[1] for p in fake.writes], ["stop", "start", "start"])
        self.assertEqual([state for phase, state in phases if phase == "START_REQUESTED"],
                         ["ShuttingDown", "Shutdown"])
        posts = [index for index, (_, method, *_rest) in enumerate(fake.calls) if method == "POST"]
        self.assertTrue(all(fake.calls[index - 1][1] == "GET" for index in posts))

    def test_prolonged_shutdown_after_conflict_retains_attempt_for_stopped_machine(self):
        for stopped in ("Shutdown", "Stopped"):
            with self.subTest(stopped=stopped):
                fake = Scripted(Clock(), starts=[
                    (409, ("Available",) + ("ShuttingDown",) * 30 + (stopped,)),
                    (None, ("Starting", "Available")),
                ])
                phases = []
                result = self.invoke(fake, progress=lambda phase, state: phases.append((phase, state)))
                self.assertEqual((result.provider, result.agent), ("RESTART_CONFIRMED", "AGENT_PROCESS_STARTED"))
                self.assertEqual([p.rsplit("/", 1)[1] for p in fake.writes], ["stop", "start", "start"])
                self.assertEqual([state for phase, state in phases if phase == "START_REQUESTED"],
                                 ["ShuttingDown", stopped])
                self.assertGreaterEqual(fake.clock(), 60)
                self.assertLess(fake.clock(), 180)
                self.assertEqual(sum(path == "/user" for path, *_ in fake.calls), 1)

    def test_conflicting_transition_start_waits_to_deadline_without_second_post(self):
        fake = Scripted(Clock(), starts=[(409, ("ShuttingDown",))])
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING") as caught:
            self.invoke(fake, resume_check=lambda *_, **__: self.fail("RESUME called"))
        self.assertEqual(caught.exception.state, "ShuttingDown")
        self.assertEqual([p.rsplit("/", 1)[1] for p in fake.writes], ["stop", "start"])
        self.assertEqual(fake.clock(), 180)

    def test_unknown_start_after_shutdown_conflict_is_never_replayed(self):
        fake = Scripted(Clock(), starts=[
            (409, ("ShuttingDown", "Shutdown")),
            (0, ("ShuttingDown", "Shutdown")),
        ])
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            self.invoke(fake, resume_check=lambda *_, **__: self.fail("RESUME called"))
        self.assertEqual([p.rsplit("/", 1)[1] for p in fake.writes], ["stop", "start", "start"])
        self.assertEqual(fake.clock(), 180)

    def test_conflict_then_starting_switches_to_reads_only(self):
        fake = Scripted(Clock(), state="ShuttingDown", starts=[
            (409, ("ShuttingDown", "Starting", "Shutdown", "Available")),
        ])
        result = self.invoke(fake, idle_check=lambda *_, **__: self.fail("idle called"))
        self.assertEqual(result.provider, "STARTED_FROM_TRANSITION")
        self.assertEqual(fake.writes, ["/user/codespaces/" + MACHINE + "/start"])

    def test_conflict_limit_is_six_total_start_attempts(self):
        fake = Scripted(Clock(), state="Shutdown", starts=[(409, ("Shutdown",))] * 8)
        with self.assertRaisesRegex(Refusal, "START_RETRY_LIMIT"):
            self.invoke(fake)
        self.assertEqual(len(fake.writes), MAX_START_ATTEMPTS)
        self.assertEqual(MAX_START_ATTEMPTS, 6)
        self.assertLess(fake.clock(), 180)

    def test_unknown_start_responses_never_replay(self):
        for status in (0, 408, 429, 500, 502, 503, 504):
            with self.subTest(status=status):
                fake = Scripted(Clock(), state="ShuttingDown", starts=[(status, ("ShuttingDown", "Shutdown", "Available"))])
                self.assertEqual(self.invoke(fake).provider, "STARTED_FROM_TRANSITION")
                self.assertEqual(len(fake.writes), 1)
                fake = Scripted(Clock(), state="ShuttingDown", starts=[(status, ("ShuttingDown", "Shutdown"))])
                with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
                    self.invoke(fake)
                self.assertEqual(len(fake.writes), 1)
                self.assertEqual(fake.clock(), 180)

    def test_busy_idle_or_unreviewed_restart_never_stops(self):
        fake = Scripted(Clock())
        with self.assertRaisesRegex(Refusal, "STOP_IDLE_NOT_CONFIRMED"):
            self.invoke(fake, idle_check=lambda *_, **__: False)
        self.assertFalse(fake.writes)
        fake.info["devcontainer_path"] = "legacy"
        with self.assertRaisesRegex(Refusal, "STARTUP_REVIEW_REQUIRED"):
            self.invoke(fake, idle_check=lambda *_, **__: self.fail("idle called"))
        self.assertFalse(fake.writes)

    def test_identity_and_config_change_after_stop_prevent_start(self):
        for change in ({"id": 8}, {"owner": {"id": 10, "login": "changed"}},
                       {"repository": {"id": 5}}, {"devcontainer_path": "legacy"}):
            with self.subTest(change=change):
                fake = Scripted(Clock(), stop=(None, ("ShuttingDown", change)))
                with self.assertRaises(Refusal):
                    self.invoke(fake)
                self.assertEqual(fake.writes, ["/user/codespaces/" + MACHINE + "/stop"])

    def test_config_change_after_conflict_prevents_retry(self):
        fake = Scripted(Clock(), state="ShuttingDown", starts=[(409, ({"devcontainer_path": "legacy"},))])
        with self.assertRaisesRegex(Refusal, "STARTUP_REVIEW_REQUIRED"):
            self.invoke(fake)
        self.assertEqual(len(fake.writes), 1)

    def test_hard_write_and_read_failures_are_immediate(self):
        expected = {402: "QUOTA_OR_BILLING_BLOCKED", 401: "HOST_AUTHORIZATION_REQUIRED",
                    403: "HOST_AUTHORIZATION_REQUIRED", 404: "EXACT_MACHINE_NOT_FOUND"}
        for status, code in expected.items():
            with self.subTest(status=status):
                fake = Scripted(Clock(), state="ShuttingDown", starts=[(status, ())])
                with self.assertRaisesRegex(Refusal, code):
                    self.invoke(fake)
                self.assertEqual(len(fake.writes), 1)
                self.assertEqual(fake.clock(), 0)
                fake = Scripted(Clock(), state="ShuttingDown", starts=[(0, (APIError(status),))])
                with self.assertRaisesRegex(Refusal, code):
                    self.invoke(fake)
                self.assertEqual(len(fake.writes), 1)
                self.assertEqual(fake.clock(), 0)

    def test_stopped_and_starting_origins_do_not_claim_round_trip(self):
        fake = Scripted(Clock(), state="Shutdown", starts=[(None, ("Available",))])
        self.assertEqual(self.invoke(fake).provider, "STARTED_FROM_STOPPED")
        self.assertEqual(fake.writes, ["/user/codespaces/" + MACHINE + "/start"])
        fake = Scripted(Clock(), state="Starting")
        fake.read_queue = ["Starting", "Available"]
        self.assertEqual(self.invoke(fake).provider, "STARTED_FROM_TRANSITION")
        self.assertFalse(fake.writes)

    def test_plain_start_can_accept_concurrent_start_without_own_post(self):
        fake = Scripted(Clock(), state="Shutdown")
        fake.read_queue = ["Shutdown", "Available"]
        result = self.invoke(fake, "start")
        self.assertEqual((result.provider, result.agent), ("ALREADY_IN_STATE", "AGENT_PROCESS_STARTED"))
        self.assertFalse(fake.writes)
        self.assertEqual(fake.clock(), 0)

    def test_plain_start_does_not_inherit_restart_transition_permission(self):
        fake = Scripted(Clock(), state="ShuttingDown")
        with self.assertRaisesRegex(Refusal, "TRANSITION_PENDING"):
            self.invoke(fake, "start", resume_check=lambda *_, **__: self.fail("RESUME called"))
        self.assertFalse(fake.writes)

    def test_replay_refused_before_resolution_or_idle(self):
        for action in ("start", "stop", "restart", "resume"):
            with self.subTest(action=action):
                fake = Scripted(Clock())
                with self.assertRaisesRegex(Refusal, "MUTATION_REPLAY_REFUSED"):
                    self.invoke(fake, action, run_attempt=2)
                self.assertFalse(fake.calls)
        fake = Scripted(Clock())
        self.assertEqual(self.invoke(fake, "status", run_attempt=2).provider, "STATUS")
        self.assertFalse(fake.writes)

    def test_one_lifecycle_deadline_clamps_all_io_and_sleeps(self):
        fake = Scripted(Clock(), starts=[(500, ("ShuttingDown",))], cost=10)
        idle_timeouts = []
        def idle_check(_name, *, timeout):
            idle_timeouts.append(timeout)
            fake.clock.sleep(timeout)
            return True
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            self.invoke(fake, idle_check=idle_check)
        self.assertEqual(fake.clock(), 180)
        self.assertEqual(idle_timeouts, [45])
        for _path, _method, timeout, when in fake.calls:
            self.assertGreater(timeout, 0)
            self.assertLessEqual(timeout, min(10, 180 - when))
        self.assertLessEqual(len(fake.writes), 2)

    def test_resolution_and_idle_consume_the_same_budget(self):
        fake = Scripted(Clock(), cost=3)
        limits = []
        def idle_check(_name, *, timeout):
            limits.append(timeout)
            fake.clock.sleep(timeout)
            return True
        with self.assertRaisesRegex(Refusal, "DEADLINE_EXCEEDED"):
            self.invoke(fake, idle_check=idle_check, lifecycle_seconds=10)
        self.assertEqual(limits, [1])
        self.assertEqual(fake.clock(), 10)
        self.assertFalse(fake.writes)

    def test_slow_read_after_conflict_cannot_submit_late_post(self):
        def consume_remaining(fake):
            fake.clock.sleep(10 - fake.clock())
            return "ShuttingDown"
        fake = Scripted(Clock(), state="ShuttingDown", starts=[(409, (consume_remaining,))])
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            self.invoke(fake, lifecycle_seconds=10)
        self.assertEqual(fake.clock(), 10)
        self.assertEqual(len(fake.writes), 1)

    def test_agent_failure_preserves_provider_result_and_is_not_retried(self):
        fake = Scripted(Clock())
        calls = []
        def resume_check(*args, **kwargs):
            calls.append((args, kwargs))
            raise Refusal("AGENT_RESUME_OUTCOME_PENDING", "Available")
        result = self.invoke(fake, resume_check=resume_check)
        self.assertEqual((result.provider, result.state, result.agent),
                         ("RESTART_CONFIRMED", "Available", "AGENT_RESUME_OUTCOME_PENDING"))
        self.assertEqual(len(calls), 1)

    def test_separate_setup_budget_is_bounded(self):
        fake = Scripted(Clock(), state="Available", cost=10)
        def resume_check(*args, timeout):
            self.assertEqual(timeout, 65)
            fake.clock.sleep(timeout)
            return "AGENT_PROCESS_STARTED"
        result = self.invoke(fake, "start", resume_check=resume_check)
        self.assertEqual((result.provider, result.agent), ("ALREADY_IN_STATE", "AGENT_RESUME_OUTCOME_PENDING"))
        self.assertEqual(fake.clock(), 30 + 75)

    def test_public_output_preserves_provider_success_when_agent_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            request = Path(temporary) / "event.json"
            request.write_text(json.dumps(event("AARIS POWER START")))
            output = Path(temporary) / "outputs"
            values = {"GITHUB_EVENT_PATH": str(request), "GITHUB_OUTPUT": str(output),
                      "GH_TOKEN": "private-host-secret", "AARIS_BROKER": BROKER, "GITHUB_RUN_ATTEMPT": "1"}
            result = power.Outcome("CONFIRMED", "Available", "AGENT_SESSION_EXPIRED", "Available", "RESUMING_AGENT")
            terminal = io.StringIO()
            with patch.dict(os.environ, values), patch.object(power, "control", return_value=result), \
                    contextlib.redirect_stdout(terminal), contextlib.redirect_stderr(terminal):
                self.assertEqual(power.main(), 1)
            published = output.read_text()
            self.assertIn("result=AARIS_POWER_CONFIRMED\nstate=Available\n", published)
            self.assertIn("agent_result=AARIS_POWER_AGENT_SESSION_EXPIRED\nagent_state=Available\n", published)
            self.assertIn("phase=RESUMING_AGENT\n", published)
            self.assertNotIn("private-host-secret", terminal.getvalue() + published)


class TestSavedAgentResume(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.home = Path(self.temp.name) / "home"
        self.project = Path(self.temp.name) / "project"
        self.config = self.home / ".config/aaris-turbo"
        self.binary = self.home / ".local/share/aaris-turbo"
        self.transactions = self.config / "transactions"
        self.generations = self.binary / "generations"
        self.txn = "a" * 32
        self.current = self.generations / self.txn
        self.journal_dir = self.transactions / self.txn
        for directory in (self.config, self.binary, self.transactions, self.generations, self.current, self.journal_dir):
            directory.mkdir(parents=True, exist_ok=True)
            directory.chmod(0o700)
        self.project.mkdir()
        self.request = {"broker": BROKER, "machine": MACHINE}
        source_root = Path(__file__).resolve().parents[1] / "Turbo"
        for key, filename, target in (
            ("ensure_sha256", "ensure_agent.sh", self.project / "Tools/Turbo/ensure_agent.sh"),
            ("installer_sha256", "transaction_install.py", self.binary / "transaction_install.py"),
            ("agent_sha256", "agent.py", self.current / "agent.py"),
        ):
            data = (source_root / filename).read_bytes()
            self.write(target, data)
            self.request[key] = hashlib.sha256(data).hexdigest()
        self.write(self.current / "transaction_install.py", (self.binary / "transaction_install.py").read_bytes())
        self.write(self.current / "token", "b" * 64 + "\n")
        self.write(self.current / "endpoint", BROKER + "/agent/" + MACHINE + "\n")
        self.write(self.current / "expires_at", "1700003600\n")
        for target in (self.config / "install.lock", self.config / "agent.lock", self.journal_dir / "request.lock"):
            self.write(target, b"")
        (self.config / "current").symlink_to(self.current)
        self.journal = {"transaction_id": self.txn, "state": "READY", "machine": MACHINE,
                        "generation": 1, "candidate": str(self.current)}
        self.save_journal()
        self.backend = {"ok": True, "transaction_protocol": 1, "transaction_id": self.txn,
                        "state": "ready", "selected": True, "generation": 1, "active_generation": 1,
                        "machine": MACHINE, "expires_at": 1700003600, "running_jobs": 0, "expired_running_jobs": 0}
        self.control = {"ok": True, "paused": False, "running_jobs": 0, "expired_running_jobs": 0}
        self.calls = []
        self.launches = []
        self.identity = None
        self.callback = lambda: None
        owner = self

        class Layout:
            def active_agent(self):
                return owner.identity

        class Bridge:
            def __init__(self, endpoint, token):
                owner.assertEqual(endpoint, BROKER + "/agent/" + MACHINE)
                owner.assertEqual(token, "b" * 64)

            def post(self, operation, payload):
                owner.assertEqual(operation, "control")
                owner.assertEqual(payload, {"operation": "status", "transaction_id": owner.txn})
                owner.callback()
                owner.calls.append((operation, payload["operation"]))
                return dict(owner.control)

            def transaction(self, txn, operation):
                owner.assertEqual((txn, operation), (owner.txn, "status"))
                owner.callback()
                owner.calls.append(("transaction", operation))
                return dict(owner.backend)

        def launch(layout, generation):
            self.callback()
            self.launches.append(str(generation))
            return {"pid": 12, "argv": ["python3", str(generation / "agent.py")]}

        self.installer = types.SimpleNamespace(Layout=Layout, InstallError=RuntimeError,
                                              launch_agent=launch, same_process=lambda identity: True)
        self.agent = types.SimpleNamespace(Bridge=Bridge)
        mock = patch.object(remote_resume, "load_module", side_effect=lambda name, *_: self.installer if name.endswith("installer") else self.agent)
        self.loader = mock.start()
        self.addCleanup(mock.stop)

    def write(self, target, data):
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data.encode() if isinstance(data, str) else data)
        target.chmod(0o600)

    def save_journal(self):
        self.write(self.journal_dir / "state.json", json.dumps(self.journal))

    def snapshot(self):
        result = {}
        for path in sorted(Path(self.temp.name).rglob("*")):
            info = path.lstat()
            value = os.readlink(path) if path.is_symlink() else path.read_bytes() if path.is_file() else None
            result[str(path)] = (stat.S_IMODE(info.st_mode), info.st_ino, value)
        return result

    def invoke(self):
        return remote_resume.resume(self.request, home=self.home, project=self.project, clock=lambda: 1700000000)

    def refuses_without_writes(self, code):
        before = self.snapshot()
        with self.assertRaisesRegex(remote_resume.ResumeRefusal, code):
            self.invoke()
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(self.launches)

    def assert_locked(self, path):
        with open(path, "r+b") as held:
            with self.assertRaises(BlockingIOError):
                fcntl.flock(held.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)

    def test_valid_resume_holds_install_and_request_locks(self):
        def check():
            self.assert_locked(self.config / "install.lock")
            self.assert_locked(self.journal_dir / "request.lock")
        self.callback = check
        before = self.snapshot()
        self.assertEqual(self.invoke(), "AGENT_PROCESS_STARTED")
        self.assertEqual(len(self.launches), 1)
        self.assertEqual(self.calls, [("control", "status"), ("transaction", "status"), ("control", "status")])
        self.assertEqual(before, self.snapshot())  # Mock launch; no provisioning effects.

    def test_already_running_does_not_launch(self):
        self.identity = {"pid": 12, "argv": ["python3", str(self.current / "agent.py")]}
        self.assertEqual(self.invoke(), "AGENT_ALREADY_RUNNING")
        self.assertFalse(self.launches)

    def test_existing_locks_busy_never_repaired_or_removed(self):
        for path in (self.config / "install.lock", self.journal_dir / "request.lock", self.config / "agent.lock"):
            with self.subTest(path=path), open(path, "r+b") as held:
                fcntl.flock(held.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
                self.refuses_without_writes("AGENT_BUSY")
        self.assertFalse(self.calls)

    def test_unfinished_journals_and_rollback_intent_refuse(self):
        for state in ("PREPARED", "STAGED", "DRAINING", "RECONCILE_REQUIRED", "FAILED", "UNKNOWN"):
            self.journal["state"] = state
            self.save_journal()
            self.refuses_without_writes("AGENT_RECONCILIATION_REQUIRED")
        self.journal["state"] = "READY"
        self.save_journal()
        self.write(self.journal_dir / "rollback.request", "rollback\n")
        self.refuses_without_writes("AGENT_RECONCILIATION_REQUIRED")
        self.assertFalse(self.calls)

    def test_source_and_target_mismatch_never_execute(self):
        self.journal["machine"] = "other-machine"
        self.save_journal()
        self.refuses_without_writes("AGENT_CONTEXT_MISMATCH")
        self.journal["machine"] = MACHINE
        self.save_journal()
        self.write(self.current / "agent.py", "raise RuntimeError('must not run')\n")
        self.refuses_without_writes("AGENT_SOURCE_MISMATCH")
        self.assertFalse(self.loader.called)

    def test_session_expiry_permissions_missing_and_fifo(self):
        token = self.current / "token"
        token.chmod(0o644)
        self.refuses_without_writes("AGENT_SESSION_UNSAFE")
        token.chmod(0o600)
        self.write(self.current / "expires_at", "1699999999\n")
        self.refuses_without_writes("AGENT_SESSION_EXPIRED")
        self.write(self.current / "expires_at", "1700003600\n")
        token.unlink()
        self.refuses_without_writes("AGENT_SESSION_MISSING")
        os.mkfifo(token, 0o600)
        with self.assertRaisesRegex(remote_resume.ResumeRefusal, "AGENT_SESSION_UNSAFE"):
            self.invoke()  # O_NONBLOCK ensures this never waits for a writer.
        self.assertFalse(self.launches)

    def test_symlink_log_and_missing_locks_fail_without_touching_target(self):
        outside = Path(self.temp.name) / "unrelated"
        self.write(outside, "keep me")
        (self.config / "agent.log").symlink_to(outside)
        self.refuses_without_writes("AGENT_SESSION_UNSAFE")
        (self.config / "agent.log").unlink()
        (self.config / "install.lock").unlink()
        self.refuses_without_writes("AGENT_SESSION_MISSING")

    def test_backend_busy_paused_and_mismatch_never_launch(self):
        for key, value in (("paused", True), ("running_jobs", 1), ("expired_running_jobs", 1)):
            original = dict(self.control)
            self.control[key] = value
            self.refuses_without_writes("AGENT_BUSY")
            self.control = original
        for key, value in (("state", "draining"), ("selected", False), ("generation", 2),
                           ("active_generation", 2), ("transaction_id", "c" * 32),
                           ("machine", "other-machine"), ("expires_at", 1700003601)):
            original = dict(self.backend)
            self.backend[key] = value
            self.refuses_without_writes("AGENT_CONTEXT_MISMATCH")
            self.backend = original

    def test_untrusted_errors_and_zero_exit_style_results_stay_private(self):
        for outcome in (RuntimeError("private secret body"), remote_resume.ResumeRefusal("private secret"), "private secret"):
            output = io.StringIO()
            mock = patch.object(remote_resume, "resume", side_effect=outcome) if isinstance(outcome, Exception) else patch.object(remote_resume, "resume", return_value=outcome)
            with mock, contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
                self.assertEqual(remote_resume.main({}), 1)
            self.assertEqual(output.getvalue(), "AARIS_POWER_AGENT_UNCONFIRMED\n")


if __name__ == "__main__":
    unittest.main()
