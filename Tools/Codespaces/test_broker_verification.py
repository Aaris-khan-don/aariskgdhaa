#!/usr/bin/env python3
"""Offline broker transport and saved-deployment recovery checks.

The real urllib opener, redirect processor and response parser run against an
in-memory HTTPS handler. No request reaches an account or external network.
"""
import contextlib
from email.message import Message
import io
import json
import os
import signal
import socket
import ssl
import subprocess
import sys
import threading
import time
import unittest
import urllib.error
import urllib.request
import urllib.response
from unittest.mock import Mock, patch

import switch_controller as subject
import test_switch_controller as fixtures


TOKEN = "e" * 64
NONCE = "d" * 32
PREDECESSOR = "3049dcd8e1dd9786f887af94883a16dced6784f3"
REVIEWED_BLOB = "4a04543caa3cc7d919afc1fe517640211da1e852"
PRIVATE_SENTINEL = "private-token-and-provider-body-must-not-be-published"


@contextlib.contextmanager
def controller_fixture():
    case = fixtures.ControllerTests("test_authenticated_redirect_is_not_followed")
    case.setUp()
    try:
        yield case
    finally:
        case.tearDown()


class Body(io.BytesIO):
    def __init__(self, value, *, stall=0):
        super().__init__(value)
        self.stall = stall
        self.read_sizes = []

    def read(self, size=-1):
        self.read_sizes.append(size)
        if self.stall:
            time.sleep(self.stall)
        return super().read(size)


@contextlib.contextmanager
def transport(*replies):
    """Replace only the wire, retaining urllib's actual redirect handling."""
    calls, bodies = [], []
    pending = list(replies)
    original_builder = urllib.request.build_opener

    class MemoryHTTPS(urllib.request.HTTPSHandler):
        def https_open(self, request):
            calls.append(request)
            if not pending:
                raise AssertionError("Unexpected additional HTTP request")
            item = pending.pop(0)
            if callable(item):
                item = item()
            if isinstance(item, Exception):
                raise item
            status, payload, extra_headers = item
            body = payload if isinstance(payload, Body) else Body(payload)
            bodies.append(body)
            headers = Message()
            headers["Content-Type"] = "application/json"
            for key, value in extra_headers.items():
                headers[key] = value
            response = urllib.response.addinfourl(body, headers, request.full_url, status)
            response.msg = "Fixture response"
            return response

    def build(*handlers):
        return original_builder(urllib.request.ProxyHandler({}), *handlers, MemoryHTTPS())

    with patch.object(subject.urllib.request, "build_opener", side_effect=build):
        yield calls, bodies


def proof(controller, **options):
    return controller.request_broker_proof_in_process(
        fixtures.NEW + "/broker/check", bearer=TOKEN, data={"nonce": NONCE},
        timeout=options.get("timeout", subject.CF_PROBE_TIMEOUT_SECONDS))


@contextlib.contextmanager
def local_proof_child(code):
    """Use a real owned process, replacing only its fixed local proof program."""
    children, calls, inputs = [], [], []
    original_popen = subprocess.Popen

    def spawn(argv, **options):
        calls.append({"argv": argv, "stdin": options.get("stdin"),
                      "stdout": options.get("stdout"), "stderr": options.get("stderr"),
                      "token_in_env": any(TOKEN in str(value) for value in (options.get("env") or {}).values())})
        child = original_popen(argv, **options)
        children.append(child)
        original_communicate = child.communicate

        def communicate(input=None, timeout=None):
            if input is not None:
                inputs.append(input)
            return original_communicate(input=input, timeout=timeout)

        child.communicate = communicate
        return child

    command = [sys.executable, "-I", "-c", code]
    with patch.object(subject, "broker_proof_child_command", return_value=command), \
            patch.object(subject.subprocess, "Popen", side_effect=spawn):
        try:
            yield children, calls, inputs
        finally:
            # Cleanup makes a regression fail safely without leaving test helpers.
            # Each test asserts production cleanup before this fallback executes.
            for child in children:
                if child.poll() is None:
                    child.kill()
                child.wait(timeout=2)
                for stream in (child.stdin, child.stdout, child.stderr):
                    if stream is not None and not stream.closed:
                        stream.close()


def parent_proof(controller, **options):
    return controller.request_json(
        fixtures.NEW + "/broker/check", bearer=TOKEN, data={"nonce": NONCE},
        timeout=options.get("timeout", subject.CF_PROBE_TIMEOUT_SECONDS), attempts=1, proof=True)


def blocked_child(*, status=0, ready_path=None):
    """Block in libc and ignore Python-alarm/TERM remedies; only owned kill works."""
    return "\n".join([
        "import ctypes, json, os, signal, sys",
        "json.loads(sys.stdin.buffer.read(1025))",
        "signal.signal(signal.SIGALRM, signal.SIG_IGN)",
        "signal.signal(signal.SIGTERM, signal.SIG_IGN)",
        ("print('AARIS_BROKER_HTTP_STATUS=%d', flush=True)" % status) if status else "",
        ("with open(%r, 'wb') as ready: ready.write(b'ready')" % str(ready_path)) if ready_path else "",
        "ctypes.CDLL(None).pause()",
    ])


def saved_deployment(case, *, source=fixtures.SHA):
    controller = case.c
    controller.op.update(source_sha=source, command="cf", phase="CF_PREPARE",
                         status="PAUSED", last_error="CF_EDGE_VERIFICATION_PENDING",
                         cf_preparation_started=True, cf_account="f" * 32)
    controller.config["active"] = {"broker_url": fixtures.OLD, "machine": "preserved-machine"}
    controller.credentials()  # Simulate the original pre-deployment credential creation.
    receipt = {"state": "CF_DEPLOYED_DO_PROBE_PENDING", "operation_id": fixtures.TXN,
               "source_sha": source, "account_id": "f" * 32, "broker_url": fixtures.NEW}
    path = controller.base / "operations" / fixtures.TXN / "cf-candidate.json"
    subject.atomic_json(path, receipt)
    controller.save()
    controller.runner.run = Mock(side_effect=AssertionError("Saved deployment must not be replayed"))
    return path, receipt


class TestBrokerTransport(unittest.TestCase):
    def test_real_opener_sends_authenticated_post_and_parses_bounded_json(self):
        with controller_fixture() as case, transport((200, b'{"ok":true}', {})) as (calls, bodies):
            self.assertEqual(proof(case.c), {"ok": True})
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0].full_url, fixtures.NEW + "/broker/check")
        self.assertEqual(calls[0].get_method(), "POST")
        self.assertEqual(calls[0].get_header("Authorization"), "Bearer " + TOKEN)
        self.assertEqual(json.loads(calls[0].data), {"nonce": NONCE})
        self.assertTrue(bodies[0].read_sizes)
        self.assertTrue(all(0 < size <= subject.CF_PROBE_RESPONSE_BYTES + 1
                            for size in bodies[0].read_sizes))

    def test_http_success_with_invalid_json_retains_actual_status(self):
        with controller_fixture() as case, transport((200, PRIVATE_SENTINEL.encode(), {})):
            with self.assertRaises(subject.SetupError) as caught:
                proof(case.c)
            self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_INVALID_JSON", 200))
            case.c.reporter.error(caught.exception)
            self.assertNotIn(PRIVATE_SENTINEL, case.output.getvalue())

    def test_invalid_response_encoding_is_distinct_and_retains_status(self):
        with controller_fixture() as case, transport((200, b'\xff', {})):
            with self.assertRaises(subject.SetupError) as caught:
                proof(case.c)
            self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_INVALID_ENCODING", 200))

    def test_transport_failures_have_fixed_distinct_reasons(self):
        errors = (
            (urllib.error.URLError(socket.gaierror(socket.EAI_NONAME, PRIVATE_SENTINEL)), "BROKER_DNS_FAILED"),
            (urllib.error.URLError(ssl.SSLCertVerificationError(1, PRIVATE_SENTINEL)), "BROKER_TLS_FAILED"),
            (urllib.error.URLError(TimeoutError(PRIVATE_SENTINEL)), "BROKER_TIMEOUT"),
            (TimeoutError(PRIVATE_SENTINEL), "BROKER_TIMEOUT"),
            (urllib.error.URLError(ConnectionResetError(PRIVATE_SENTINEL)), "BROKER_CONNECTION_FAILED"),
        )
        for error, code in errors:
            with self.subTest(code=code, wrapped=isinstance(error, urllib.error.URLError)), \
                    controller_fixture() as case, transport(error) as (calls, _):
                with self.assertRaises(subject.SetupError) as caught:
                    proof(case.c)
                self.assertEqual((caught.exception.code, caught.exception.http), (code, 0))
                self.assertEqual(len(calls), 1)
                case.c.reporter.error(caught.exception)
                self.assertNotIn(PRIVATE_SENTINEL, case.output.getvalue())

    def test_http_failure_preserves_status_without_provider_body(self):
        with controller_fixture() as case, transport((503, PRIVATE_SENTINEL.encode(), {})) as (calls, _):
            with self.assertRaises(subject.SetupError) as caught:
                proof(case.c)
            self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_HTTP_FAILED", 503))
            self.assertEqual(len(calls), 1)
            case.c.reporter.error(caught.exception)
            self.assertNotIn(PRIVATE_SENTINEL, case.output.getvalue())

    def test_redirect_processor_does_not_forward_bearer_to_another_host(self):
        reply = (302, b"", {"Location": "https://different-host.invalid/collect"})
        with controller_fixture() as case, transport(reply) as (calls, _):
            with self.assertRaises(subject.SetupError) as caught:
                proof(case.c)
            self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_REDIRECT_REFUSED", 302))
            self.assertEqual(len(calls), 1)
            self.assertEqual(calls[0].full_url, fixtures.NEW + "/broker/check")

    def test_oversized_body_stops_before_parsing_or_unbounded_read(self):
        limit = subject.CF_PROBE_RESPONSE_BYTES
        with controller_fixture() as case, transport((200, b" " * (limit + 10), {})) as (_, bodies):
            with self.assertRaises(subject.SetupError) as caught:
                proof(case.c)
            self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_RESPONSE_TOO_LARGE", 200))
            self.assertTrue(all(0 < size <= limit + 1 for size in bodies[0].read_sizes))

@unittest.skipUnless(os.name == "posix", "Owned subprocess tests require POSIX")
class TestBrokerProofProcess(unittest.TestCase):
    def test_bounded_request_uses_stdin_without_token_in_arguments_or_logs(self):
        program = "\n".join([
            "import json, sys",
            "request = json.loads(sys.stdin.buffer.read(1025))",
            "sys.stderr.write(%r)" % PRIVATE_SENTINEL,
            "print('AARIS_BROKER_HTTP_STATUS=200', flush=True)",
            "print(json.dumps({'ok': True, 'value': {'nonce': request['data']['nonce']}}))",
        ])
        with controller_fixture() as case, local_proof_child(program) as (children, calls, inputs):
            self.assertEqual(parent_proof(case.c), {"nonce": NONCE})
            self.assertEqual(len(children), 1)
            self.assertEqual(children[0].returncode, 0)
            self.assertEqual(len(inputs), 1)
            self.assertLessEqual(len(inputs[0]), subject.CF_PROBE_INPUT_BYTES)
            sent = json.loads(inputs[0])
            self.assertEqual(sent["bearer"], TOKEN)
            self.assertEqual(sent["data"], {"nonce": NONCE})
            self.assertEqual(sent["url"], fixtures.NEW + "/broker/check")
            self.assertNotIn(TOKEN, " ".join(calls[0]["argv"]))
            self.assertFalse(calls[0]["token_in_env"])
            self.assertEqual(calls[0]["stdin"], subprocess.PIPE)
            self.assertEqual(calls[0]["stderr"], subprocess.DEVNULL)
            self.assertNotIn(TOKEN, case.output.getvalue())
            self.assertNotIn(PRIVATE_SENTINEL, case.output.getvalue())

    def test_parent_timeout_kills_and_reaps_native_blocking_child_and_retains_status(self):
        for status in (0, 200):
            with self.subTest(status=status), controller_fixture() as case:
                ready = case.c.base / "proof-child-ready"
                with local_proof_child(blocked_child(status=status, ready_path=ready)) as (children, _, _):
                    started = time.monotonic()
                    with self.assertRaises(subject.SetupError) as caught:
                        parent_proof(case.c, timeout=0.3)
                    self.assertEqual((caught.exception.code, caught.exception.http), ("BROKER_TIMEOUT", status))
                    self.assertLess(time.monotonic() - started, 2)
                    self.assertEqual(ready.read_bytes(), b"ready")
                    self.assertEqual(len(children), 1)
                    self.assertEqual(children[0].returncode, -signal.SIGKILL)
                    with self.assertRaises(ChildProcessError):
                        os.waitpid(children[0].pid, os.WNOHANG)

    def test_actual_internal_child_rejects_bounded_bad_input_without_network(self):
        for value in (b"{", b"x" * (subject.CF_PROBE_INPUT_BYTES + 1)):
            with self.subTest(oversized=len(value) > subject.CF_PROBE_INPUT_BYTES):
                result = subprocess.run(subject.broker_proof_child_command(), input=value,
                                        stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=3, check=False)
                self.assertEqual(result.returncode, 0)
                self.assertEqual(result.stderr, b"")
                self.assertLessEqual(len(result.stdout), subject.CF_PROBE_OUTPUT_BYTES)
                response = json.loads(result.stdout)
                self.assertEqual(response, {"ok": False, "code": "BROKER_PROOF_INPUT_INVALID", "http": 0})

    def test_parent_refuses_oversized_request_before_creating_a_process(self):
        with controller_fixture() as case, patch.object(subject.subprocess, "Popen") as spawn:
            with self.assertRaises(subject.SetupError) as caught:
                case.c.request_broker_proof(
                    fixtures.NEW + "/broker/check", bearer=TOKEN,
                    data={"nonce": NONCE, "extra": "x" * subject.CF_PROBE_INPUT_BYTES}, timeout=1)
            self.assertEqual(caught.exception.code, "BROKER_PROOF_INPUT_INVALID")
            spawn.assert_not_called()

    def test_malformed_or_oversized_child_output_has_only_fixed_safe_diagnostics(self):
        for payload, expected in ((PRIVATE_SENTINEL, "BROKER_PROOF_RESPONSE_INVALID"),
                                  ("x" * (subject.CF_PROBE_OUTPUT_BYTES + 1), "BROKER_RESPONSE_TOO_LARGE"),
                                  (json.dumps({"ok": False, "code": PRIVATE_SENTINEL, "http": 200}),
                                   "BROKER_PROOF_RESPONSE_INVALID")):
            program = "import sys; sys.stdin.buffer.read(1025); print(%r)" % payload
            with self.subTest(reason=expected), controller_fixture() as case, local_proof_child(program) as (children, _, _):
                with self.assertRaises(subject.SetupError) as caught:
                    parent_proof(case.c)
                self.assertEqual(caught.exception.code, expected)
                case.c.reporter.error(caught.exception)
                self.assertNotIn(PRIVATE_SENTINEL, case.output.getvalue())
                self.assertEqual(children[0].returncode, 0)

    @unittest.skipUnless(hasattr(signal, "setitimer"), "Caller timer check requires POSIX alarms")
    def test_parent_process_does_not_steal_or_delay_existing_caller_alarm(self):
        handler, timer = signal.getsignal(signal.SIGALRM), signal.getitimer(signal.ITIMER_REAL)
        sentinel_handler = lambda *_: None
        signal.signal(signal.SIGALRM, sentinel_handler)
        signal.setitimer(signal.ITIMER_REAL, 2)
        program = ("import sys; sys.stdin.buffer.read(1025); "
                   "print('AARIS_BROKER_HTTP_STATUS=200'); print('{\"ok\":true,\"value\":{}}')")
        try:
            with controller_fixture() as case, local_proof_child(program):
                self.assertEqual(parent_proof(case.c, timeout=1), {})
            self.assertIs(signal.getsignal(signal.SIGALRM), sentinel_handler)
            remaining, interval = signal.getitimer(signal.ITIMER_REAL)
            self.assertGreater(remaining, 1)
            self.assertLessEqual(remaining, 2)
            self.assertEqual(interval, 0)
        finally:
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, handler)
            if timer[0]:
                signal.setitimer(signal.ITIMER_REAL, *timer)

    def test_sigint_cancellation_reaps_owned_child_and_preserves_saved_deployment(self):
        for exception in (KeyboardInterrupt, subject.Cancelled):
            with self.subTest(exception=exception.__name__), controller_fixture() as case:
                receipt, _ = saved_deployment(case)
                before = (receipt.read_bytes(), case.c.secrets_file().read_bytes(), dict(case.c.config["active"]))
                ready = case.c.base / "proof-child-ready"
                stop, sent, saw_ready = threading.Event(), threading.Event(), threading.Event()

                def interrupt_when_ready():
                    expires = time.monotonic() + 2
                    while not stop.wait(0.005):
                        if ready.exists():
                            saw_ready.set()
                            break
                        if time.monotonic() >= expires:
                            break
                    if not stop.is_set():
                        sent.set()
                        os.kill(os.getpid(), signal.SIGINT)

                def interrupted(signum, _frame):
                    raise exception(signum) if exception is subject.Cancelled else KeyboardInterrupt()

                old_handler = signal.getsignal(signal.SIGINT)
                signal.signal(signal.SIGINT, interrupted)
                monitor = threading.Thread(target=interrupt_when_ready)
                with local_proof_child(blocked_child(ready_path=ready)) as (children, _, _):
                    started = time.monotonic()
                    try:
                        monitor.start()
                        with self.assertRaises(exception):
                            case.c.cf_prepare()
                    finally:
                        stop.set()
                        monitor.join(timeout=3)
                        signal.signal(signal.SIGINT, old_handler)
                    self.assertFalse(monitor.is_alive())
                    self.assertTrue(sent.is_set())
                    self.assertTrue(saw_ready.is_set())
                    self.assertLess(time.monotonic() - started, 3)
                    self.assertEqual(len(children), 1)
                    self.assertEqual(children[0].returncode, -signal.SIGKILL)
                    with self.assertRaises(ChildProcessError):
                        os.waitpid(children[0].pid, os.WNOHANG)
                self.assertEqual((receipt.read_bytes(), case.c.secrets_file().read_bytes(), case.c.config["active"]), before)
                self.assertNotIn("candidate", case.c.op)
                case.c.runner.run.assert_not_called()


class TestSavedBrokerRecovery(unittest.TestCase):
    def test_explicit_cf_resume_reuses_pending_but_never_starts_a_new_completed_switch(self):
        with controller_fixture() as case:
            path, receipt = saved_deployment(case)
            credential_bytes = case.c.secrets_file().read_bytes()
            with patch.object(subject.secrets, "token_hex", side_effect=AssertionError("Resume must not create a new switch")):
                case.c.load_operation("cf", resume=True)
                self.assertEqual(case.c.op["id"], receipt["operation_id"])
                self.assertEqual(case.c.op["source_sha"], receipt["source_sha"])
                self.assertEqual(case.c.secrets_file().read_bytes(), credential_bytes)
                case.c.op["status"] = "COMPLETE"
                case.c.save()
                config_bytes = case.c.config_file.read_bytes()
                receipt_bytes = path.read_bytes()
                with self.assertRaisesRegex(subject.SetupError, "NO_PENDING_OPERATION"):
                    case.c.load_operation("cf", resume=True)
                self.assertEqual(case.c.op["id"], receipt["operation_id"])
                self.assertEqual(case.c.config_file.read_bytes(), config_bytes)
                self.assertEqual(path.read_bytes(), receipt_bytes)
                self.assertEqual(case.c.secrets_file().read_bytes(), credential_bytes)
                case.c.runner.run.assert_not_called()

    def test_slow_cold_proof_can_succeed_inside_the_new_per_request_budget(self):
        with controller_fixture() as case:
            _, receipt = saved_deployment(case)
            original_credentials = case.c.secrets_file().read_bytes()
            clock = [0.0]

            def delayed_reply():
                request = calls[-1]
                if request.timeout < 9.3:
                    clock[0] += request.timeout
                    raise TimeoutError("cold edge exceeded the previous short socket timeout")
                clock[0] += 9.3
                nonce = json.loads(request.data)["nonce"]
                value = {"nonce": nonce, "storage_ready": True, "service": "aaris-turbo",
                         "transaction_protocol": 1, "source_sha": receipt["source_sha"],
                         "deployment_operation": receipt["operation_id"]}
                return 200, json.dumps(value).encode(), {}

            with transport(*([delayed_reply] * 20)) as (calls, _), \
                    patch.object(subject.time, "monotonic", side_effect=lambda: clock[0]), \
                    patch.object(subject.time, "sleep", side_effect=lambda seconds: clock.__setitem__(0, clock[0] + seconds)):
                # This case exercises the child transport and full proof
                # validation, with no spawned process or external network.
                def in_process(url, **options):
                    self.assertTrue(options["proof"])
                    return case.c.request_broker_proof_in_process(
                        url, bearer=options["bearer"], data=options["data"], timeout=options["timeout"])
                with patch.object(case.c, "request_json", side_effect=in_process):
                    case.c.cf_prepare()
            self.assertEqual(len(calls), 1)
            self.assertEqual(clock[0], 9.3)
            self.assertLessEqual(calls[0].timeout, subject.CF_PROBE_TIMEOUT_SECONDS)
            self.assertEqual(case.c.op["candidate"], receipt)
            self.assertEqual(case.c.secrets_file().read_bytes(), original_credentials)
            case.c.runner.run.assert_not_called()

    def test_pending_then_success_reuses_receipt_and_never_redeploys_or_rewrites_credentials(self):
        with controller_fixture() as case:
            path, receipt = saved_deployment(case)
            original_receipt = path.read_bytes()
            original_credentials = case.c.secrets_file().read_bytes()
            original_active = dict(case.c.config["active"])
            clock, attempts = [0.0], []

            def fail(_url, **options):
                self.assertTrue(options["proof"])
                self.assertEqual(options["attempts"], 1)
                self.assertLessEqual(options["timeout"], subject.CF_PROBE_TIMEOUT_SECONDS)
                self.assertLessEqual(options["timeout"], subject.CF_EDGE_WAIT_SECONDS - clock[0])
                attempts.append(options)
                clock[0] += options["timeout"]
                raise subject.SetupError("BROKER_TIMEOUT")

            case.c.request_json = Mock(side_effect=fail)
            with patch.object(subject.time, "monotonic", side_effect=lambda: clock[0]), \
                    patch.object(subject.time, "sleep", side_effect=lambda seconds: clock.__setitem__(0, clock[0] + seconds)):
                with self.assertRaises(subject.SetupError) as caught:
                    case.c.cf_prepare()
            self.assertEqual((caught.exception.code, caught.exception.rc), ("CF_EDGE_VERIFICATION_PENDING", 75))
            self.assertEqual(caught.exception.cause, "BROKER_TIMEOUT")
            self.assertLessEqual(clock[0], subject.CF_EDGE_WAIT_SECONDS)
            self.assertGreater(len(attempts), 1)
            self.assertEqual(len({attempt["data"]["nonce"] for attempt in attempts}), len(attempts))
            self.assertNotIn("candidate", case.c.op)
            self.assertEqual(case.c.secrets_file().read_bytes(), original_credentials)
            self.assertEqual(path.read_bytes(), original_receipt)

            def ready(_url, **options):
                return {"nonce": options["data"]["nonce"], "storage_ready": True, "service": "aaris-turbo",
                        "transaction_protocol": 1, "source_sha": receipt["source_sha"],
                        "deployment_operation": receipt["operation_id"]}

            case.c.request_json = Mock(side_effect=ready)
            case.c.cf_prepare()
            self.assertEqual(case.c.op["candidate"], receipt)
            self.assertEqual(case.c.secrets_file().read_bytes(), original_credentials)
            self.assertEqual(path.read_bytes(), original_receipt)
            self.assertEqual(case.c.config["active"], original_active)
            case.c.runner.run.assert_not_called()

    def test_absent_or_invalid_saved_probe_token_is_never_regenerated(self):
        for failure in ("missing_file", "missing_token", "invalid_token"):
            with self.subTest(failure=failure), controller_fixture() as case:
                path, _ = saved_deployment(case)
                secret = case.c.secrets_file()
                if failure == "missing_file":
                    secret.unlink()
                else:
                    value = json.loads(secret.read_bytes())
                    if failure == "missing_token":
                        value.pop("probe_token")
                    else:
                        value["probe_token"] = "wrong-private-value"
                    subject.atomic_json(secret, value)
                before = secret.read_bytes() if secret.exists() else None
                receipt = path.read_bytes()
                case.c.request_json = Mock(side_effect=AssertionError("No proof without the original credential"))
                with self.assertRaises(subject.SetupError) as caught:
                    case.c.cf_prepare()
                self.assertEqual(caught.exception.code, "CF_SAVED_PROBE_CREDENTIAL_REQUIRED")
                self.assertEqual(secret.read_bytes() if secret.exists() else None, before)
                self.assertEqual(path.read_bytes(), receipt)
                self.assertNotIn("candidate", case.c.op)
                case.c.request_json.assert_not_called()
                case.c.runner.run.assert_not_called()

    def test_tls_redirect_and_malformed_proofs_stop_without_retries_or_acceptance(self):
        for code, http in (("BROKER_TLS_FAILED", 0), ("BROKER_REDIRECT_REFUSED", 302),
                           ("BROKER_INVALID_JSON", 200), ("BROKER_INVALID_ENCODING", 200),
                           ("BROKER_RESPONSE_TOO_LARGE", 200)):
            with self.subTest(code=code), controller_fixture() as case:
                path, _ = saved_deployment(case)
                before = (path.read_bytes(), case.c.secrets_file().read_bytes(), dict(case.c.config["active"]))
                case.c.request_json = Mock(side_effect=subject.SetupError(code, http=http))
                with patch.object(subject.time, "sleep", side_effect=AssertionError("Hard proof failure must not retry")), \
                        self.assertRaises(subject.SetupError) as caught:
                    case.c.cf_prepare()
                self.assertEqual((caught.exception.code, caught.exception.http), (code, http))
                case.c.request_json.assert_called_once()
                self.assertNotIn("candidate", case.c.op)
                self.assertEqual((path.read_bytes(), case.c.secrets_file().read_bytes(), case.c.config["active"]), before)
                case.c.runner.run.assert_not_called()

    def test_wrong_authenticated_proof_never_accepts_candidate_or_changes_active(self):
        for field, wrong in (("nonce", "0" * 32), ("source_sha", "0" * 40),
                             ("deployment_operation", "0" * 32), ("storage_ready", False),
                             ("service", "other"), ("transaction_protocol", 2)):
            with self.subTest(field=field), controller_fixture() as case:
                path, receipt = saved_deployment(case)
                before = (path.read_bytes(), case.c.secrets_file().read_bytes(), dict(case.c.config["active"]))
                def wrong_proof(_url, **options):
                    value = {"nonce": options["data"]["nonce"], "storage_ready": True, "service": "aaris-turbo",
                             "transaction_protocol": 1, "source_sha": receipt["source_sha"],
                             "deployment_operation": receipt["operation_id"]}
                    value[field] = wrong
                    return value
                case.c.request_json = Mock(side_effect=wrong_proof)
                with self.assertRaisesRegex(subject.SetupError, "CF_DURABLE_OBJECT_PROBE_FAILED"):
                    case.c.cf_prepare()
                self.assertEqual((path.read_bytes(), case.c.secrets_file().read_bytes(), case.c.config["active"]), before)
                self.assertNotIn("candidate", case.c.op)
                case.c.runner.run.assert_not_called()

    def test_error_box_keeps_only_fixed_underlying_cause(self):
        for cause, expected in (("BROKER_TIMEOUT", "BROKER_TIMEOUT"), (PRIVATE_SENTINEL, None)):
            with self.subTest(known=expected is not None), controller_fixture() as case:
                failure = subject.SetupError("CF_EDGE_VERIFICATION_PENDING", rc=75, cause=cause)
                case.c.reporter.error(failure)
                output = case.output.getvalue()
                if expected:
                    self.assertIn("broker_failure=" + expected, output)
                self.assertNotIn(PRIVATE_SENTINEL, output)


class TestPendingProbeRuntimeMigration(unittest.TestCase):
    def test_reviewed_reader_upgrade_preserves_remote_identity_and_original_credential(self):
        with controller_fixture() as case:
            path, _ = saved_deployment(case, source=PREDECESSOR)
            case.c.op["runtime_sha"] = PREDECESSOR
            case.c.saved_controller_blob = Mock(return_value=REVIEWED_BLOB)
            case.c.installed_sha = Mock(return_value=fixtures.SHA)
            case.c.request_json = Mock(side_effect=AssertionError("Migration must not contact the broker"))
            before = (path.read_bytes(), case.c.secrets_file().read_bytes(), dict(case.c.config["active"]))
            self.assertTrue(case.c.can_upgrade_cf_edge_probe(PREDECESSOR))
            with patch.object(subject.os, "execv", side_effect=AssertionError("Recognized upgrade must not run old controller")):
                case.c.resume_pinned_runtime("cf", False)
            self.assertEqual(case.c.op["runtime_sha"], fixtures.SHA)
            self.assertEqual(case.c.op["source_sha"], PREDECESSOR)
            self.assertEqual(case.c.op["id"], fixtures.TXN)
            self.assertEqual(case.c.op["cf_account"], "f" * 32)
            self.assertEqual((path.read_bytes(), case.c.secrets_file().read_bytes(), case.c.config["active"]), before)
            case.c.request_json.assert_not_called()
            case.c.runner.run.assert_not_called()

    def test_upgrade_is_refused_for_other_stage_or_later_mutation(self):
        changes = [
            {"command": "codespace"}, {"status": "RUNNING"}, {"phase": "CF_BROKER_VERIFIED"},
            {"last_error": "OTHER_FAILURE"}, {"candidate": {"unexpected": True}},
            {"committed": True}, {"dispatch_sent": True}, {"remote_prepared": True},
            {"commit_requested": True}, {"agent_ready": True}, {"run_id": 123},
        ]
        for changed in changes:
            with self.subTest(changed=changed), controller_fixture() as case:
                saved_deployment(case, source=PREDECESSOR)
                case.c.op["runtime_sha"] = PREDECESSOR
                case.c.saved_controller_blob = Mock(return_value=REVIEWED_BLOB)
                case.c.op.update(changed)
                self.assertFalse(case.c.can_upgrade_cf_edge_probe(PREDECESSOR))

    def test_upgrade_requires_reviewed_code_matching_receipt_and_saved_token(self):
        for failure in ("unknown_blob", "missing_receipt", "source", "operation", "account", "broker", "token"):
            with self.subTest(failure=failure), controller_fixture() as case:
                path, receipt = saved_deployment(case, source=PREDECESSOR)
                case.c.saved_controller_blob = Mock(return_value="0" * 40 if failure == "unknown_blob" else REVIEWED_BLOB)
                if failure == "missing_receipt":
                    path.unlink()
                elif failure == "token":
                    case.c.secrets_file().unlink()
                elif failure != "unknown_blob":
                    field, wrong = {
                        "source": ("source_sha", "0" * 40), "operation": ("operation_id", "0" * 32),
                        "account": ("account_id", "0" * 32), "broker": ("broker_url", "https://unreviewed.invalid"),
                    }[failure]
                    receipt[field] = wrong
                    subject.atomic_json(path, receipt)
                self.assertFalse(case.c.can_upgrade_cf_edge_probe(PREDECESSOR))
                case.c.runner.run.assert_not_called()


if __name__ == "__main__":
    unittest.main()
