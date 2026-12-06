#!/usr/bin/env python3
"""Real SQLite plans and local subprocess checks; no accounts or network."""
from __future__ import annotations

import copy
import json
import os
from pathlib import Path
import signal
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import terminal_client as client

MACHINE = "verified-codespace"
GENERATION = 3


class Model:
    def __init__(self, *, float_bound_numbers=False):
        self.now = 10000
        self.float_bound_numbers = float_bound_numbers
        self.db = sqlite3.connect(":memory:")
        self.db.create_function("unixepoch", 0, lambda: self.now)
        self.db.executescript("""
            CREATE TABLE config(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            CREATE TABLE commands(id TEXT PRIMARY KEY,argv_json TEXT NOT NULL,cwd TEXT NOT NULL,
             max_seconds INTEGER NOT NULL,expires_at INTEGER NOT NULL,status TEXT NOT NULL,
             created_at INTEGER NOT NULL DEFAULT(unixepoch()),started_at INTEGER,finished_at INTEGER,
             exit_code INTEGER,error TEXT);
            CREATE TABLE chunks(command_id TEXT NOT NULL,seq INTEGER NOT NULL,kind TEXT NOT NULL,
             text TEXT NOT NULL,ts INTEGER NOT NULL DEFAULT(unixepoch()),PRIMARY KEY(command_id,seq));
        """)
        self.config("agent_transaction", json.dumps({"state": "ready", "machine": MACHINE, "generation": GENERATION}))
        self.config("agent_generation", str(GENERATION))
        self.config("last_seen", str(self.now))
        self.config("dispatch_pause", "")

    def config(self, key, value):
        self.db.execute("INSERT OR REPLACE INTO config VALUES(?,?)", (key, value))

    def run(self, plan):
        assert plan["durable_object_name"] == "machine:" + MACHINE
        results = []
        for query in plan["queries"]:
            params = query.get("params", [])
            if self.float_bound_numbers:
                params = [float(value) if type(value) is int else value for value in params]
            result = self.db.execute(query["sql"], params)
            results.append({"columns": [field[0] for field in result.description] if result.description else [],
                            "rows": [list(row) for row in result.fetchall()]})
        return {"success": True, "result": {"results": results}}

    def update(self, job, status, *, exit_code=None, error="", age=0):
        self.db.execute("UPDATE commands SET status=?,started_at=?,finished_at=?,exit_code=?,error=? WHERE id=?",
                        (status, self.now - age, self.now if status in ("completed", "failed") else None,
                         exit_code, error, job["id"]))

    def chunk(self, job, seq, text, kind="stdout"):
        self.db.execute("INSERT INTO chunks(command_id,seq,kind,text) VALUES(?,?,?,?)", (job["id"], seq, kind, text))


class ClientTests(unittest.TestCase):
    def setUp(self):
        self.model = Model()
        self.job = client.prepare(["printf", "%s", "safe argument"], job_id="job_1", now=self.model.now,
                                  cwd="/workspaces/Unity-Game-Aris")

    def tearDown(self):
        self.model.db.close()

    def enqueue(self, job=None, **options):
        job = job or self.job
        response = self.model.run(client.enqueue_plan(job, MACHINE, GENERATION, **options))
        return client.interpret(job, response, kind="enqueue", limit=options.get("limit", 4), cursor=options.get("cursor", -1))

    def status(self, job=None, state=None, **options):
        job = job or self.job
        cursor = state["cursor"] if state else options.pop("cursor", -1)
        response = self.model.run(client.status_plan(job, MACHINE, GENERATION, cursor=cursor, **options))
        return client.interpret(job, response, state=state, cursor=cursor, limit=options.get("limit", 4))

    def test_real_sql_enqueues_once_and_exact_retry_only_reconciles(self):
        first = self.enqueue()
        self.assertTrue(first["inserted"])
        self.assertEqual(first["status"], "QUEUED_LIVE")
        self.model.update(self.job, "running")
        second = self.enqueue()
        self.assertFalse(second["inserted"])
        self.assertTrue(second["reconciled_existing"])
        self.assertEqual(second["status"], "RUNNING_CLAIMED")
        self.assertFalse(second["witnessed_started"])
        self.assertEqual(self.model.db.execute("SELECT COUNT(*) FROM commands").fetchone()[0], 1)

    def test_detached_unknown_outcome_retains_output_and_never_replays(self):
        self.enqueue()
        self.model.update(self.job, "outcome_unknown", error="detached_outcome_unknown", age=9000)
        self.model.chunk(self.job, 0, "prior partial output\n")
        report = self.status()
        self.assertEqual(report["status"], "OUTCOME_UNCONFIRMED")
        self.assertFalse(report["command_succeeded"])
        self.assertFalse(report["output_complete"])
        self.assertEqual(report["next_action"], "RECONCILE")
        retried = self.enqueue()
        self.assertFalse(retried["inserted"])
        self.assertEqual(retried["backend_status"], "outcome_unknown")
        self.assertEqual(self.model.db.execute("SELECT COUNT(*) FROM commands").fetchone()[0], 1)

    def test_detached_unclaimed_queue_is_abandoned_without_execution(self):
        self.enqueue()
        self.model.db.execute("UPDATE commands SET status='abandoned_queued',error='detached_never_dispatched' WHERE id=?", (self.job["id"],))
        report = self.status()
        self.assertEqual(report["status"], "ABANDONED_NOT_EXECUTED")
        self.assertEqual(report["next_action"], "RECONCILE")
        self.assertIsNone(report["exit_code"])
        self.assertFalse(report["command_succeeded"])
        self.assertFalse(self.enqueue()["inserted"])

    def test_reused_id_with_different_payload_is_refused_without_mutation(self):
        self.enqueue()
        before = self.model.db.execute("SELECT * FROM commands").fetchall()
        for changes in ({"argv": ["echo", "different"]}, {"cwd": "/workspaces/other"},
                        {"max_seconds": 42}, {"expires_at": self.job["expires_at"] + 1}):
            with self.subTest(changes=changes):
                args = {"argv": ["printf", "%s", "safe argument"], "cwd": self.job["cwd"],
                        "job_id": self.job["id"], "now": self.model.now, **changes}
                other = client.prepare(**args)
                with self.assertRaisesRegex(client.ClientError, "JOB_ID_PAYLOAD_MISMATCH"):
                    self.enqueue(other)
                self.assertEqual(self.model.db.execute("SELECT * FROM commands").fetchall(), before)

    def test_cloudflare_real_number_bindings_preserve_generation_and_backlog_guards(self):
        self.model.float_bound_numbers = True
        accepted = self.enqueue()
        self.assertTrue(accepted["inserted"])
        self.assertEqual(accepted["status"], "QUEUED_LIVE")
        response = self.model.run(client.status_plan(self.job, MACHINE, GENERATION))
        readiness = dict(zip(response["result"]["results"][0]["columns"],
                             response["result"]["results"][0]["rows"][0]))
        self.assertIs(type(readiness["expected_generation"]), int)
        self.assertIs(type(readiness["max_pending"]), int)
        other = client.prepare(["true"], job_id="different_generation", now=self.model.now)
        response = self.model.run(client.enqueue_plan(other, MACHINE, GENERATION + 1))
        rejected = client.interpret(other, response, kind="enqueue")
        self.assertEqual(rejected["status"], "GENERATION_MISMATCH")
        self.assertFalse(rejected["inserted"])
        self.assertEqual(self.model.db.execute("SELECT COUNT(*) FROM commands").fetchone()[0], 1)
        self.assertEqual(self.enqueue(other, max_pending=1)["status"], "QUEUE_CAPACITY")

    def test_readiness_guards_refuse_stale_paused_or_wrong_generation(self):
        cases = [("last_seen", str(self.model.now - 91), "OFFLINE"),
                 ("dispatch_pause", "pending-transition", "PAUSED"),
                 ("handoff_pause", "{}", "PAUSED"),
                 ("agent_generation", "4", "GENERATION_MISMATCH"),
                 ("agent_transaction", "{}", "TRANSACTION_NOT_READY"),
                 ("agent_transaction", "not-json", "TRANSACTION_NOT_READY"),
                 ("agent_transaction", json.dumps({"state": "ready", "machine": "other", "generation": 3}), "MACHINE_MISMATCH")]
        for key, value, reason in cases:
            with self.subTest(key=key, value=value):
                old = self.model.db.execute("SELECT value FROM config WHERE key=?", (key,)).fetchone()
                self.model.config(key, value)
                result = self.enqueue()
                self.assertEqual(result["status"], reason)
                self.assertFalse(result["inserted"])
                self.assertEqual(self.model.db.execute("SELECT COUNT(*) FROM commands").fetchone()[0], 0)
                if old:
                    self.model.config(key, old[0])
                else:
                    self.model.db.execute("DELETE FROM config WHERE key=?", (key,))

    def test_pending_backlog_is_bounded_and_claim_capacity_is_explained(self):
        for index in range(2):
            job = client.prepare(["true"], job_id="other_" + str(index), now=self.model.now)
            self.enqueue(job)
            self.model.update(job, "running")
        blocked = self.enqueue(max_pending=2)
        self.assertEqual(blocked["status"], "QUEUE_CAPACITY")
        accepted = self.enqueue()
        self.assertEqual(accepted["status"], "QUEUED_CAPACITY")
        self.assertTrue(accepted["inserted"])

    def test_dispatch_expiry_does_not_expire_an_already_running_command(self):
        self.enqueue()
        self.model.now = self.job["expires_at"] + 1
        self.model.config("last_seen", str(self.model.now))
        self.model.update(self.job, "running", age=1)
        self.assertEqual(self.status()["status"], "RUNNING_CLAIMED")
        self.model.update(self.job, "running", age=self.job["max_seconds"] + 91)
        result = self.status()
        self.assertEqual(result["status"], "RUNNING_OVERDUE_UNCONFIRMED")
        self.assertFalse(result["command_succeeded"])
        self.model.update(self.job, "failed", error="agent_lease_expired")
        result = self.enqueue()
        self.assertEqual(result["status"], "LEASE_EXPIRED_UNCONFIRMED")
        self.assertFalse(result["inserted"])
        self.assertFalse(result["output_complete"])

    def test_expired_absent_job_is_not_requeued(self):
        self.model.now = self.job["expires_at"] + 1
        self.model.config("last_seen", str(self.model.now))
        result = self.enqueue()
        self.assertEqual(result["status"], "QUEUE_EXPIRED")
        self.assertFalse(result["inserted"])
        self.assertEqual(self.status()["status"], "NOT_FOUND_RECONCILE")

    def test_payload_values_are_bound_and_cannot_inject_sql(self):
        payload = "'); DELETE FROM commands; -- $(touch /tmp/should-not-exist)"
        job = client.prepare(["printf", "%s", payload], job_id="injection_test", now=self.model.now)
        plan = client.enqueue_plan(job, MACHINE, GENERATION)
        self.assertTrue(all(payload not in item["sql"] for item in plan["queries"]))
        self.enqueue(job)
        row = self.model.db.execute("SELECT argv_json FROM commands").fetchone()[0]
        self.assertEqual(json.loads(row)[-1], payload)

    def test_machine_validator_matches_current_worker_contract(self):
        for machine in ("a", "ab", "bad_name", "-leading", "a" * 121):
            with self.subTest(machine=machine), self.assertRaisesRegex(client.ClientError, "INVALID_MACHINE"):
                client.status_plan(self.job, machine, GENERATION)
        self.assertEqual(client.status_plan(self.job, "a" * 120, GENERATION)["durable_object_name"],
                         "machine:" + "a" * 120)

    def test_input_limits_unicode_and_serialized_wire_ceiling(self):
        for args in (["x\0y"], [""], ["a"] * 65, ["x" * 4097], ["x" * 4096] * 5):
            with self.subTest(args_length=len(args)), self.assertRaises(client.ClientError):
                client.prepare(args, now=self.model.now)
        for cwd in ("/workspaces/../etc", "/workspaces/./x", "/workspaces//x", "/elsewhere", "/workspaces\0"):
            with self.subTest(cwd=cwd), self.assertRaisesRegex(client.ClientError, "INVALID_WORKSPACE_PATH"):
                client.prepare(["true"], cwd=cwd, now=self.model.now)
        for value in (True, False, 0, 3601, 1.0):
            with self.subTest(timeout=value), self.assertRaisesRegex(client.ClientError, "INVALID_RUNTIME"):
                client.prepare(["true"], max_seconds=value, now=self.model.now)
        for ident in ("", "has/slash", "x" * 129, 1):
            with self.subTest(ident=ident), self.assertRaisesRegex(client.ClientError, "INVALID_JOB_ID"):
                client.prepare(["true"], job_id=ident, now=self.model.now)
        valid = client.prepare(["echo", "हिंदी🙂"], now=self.model.now)
        self.assertEqual(json.loads(valid["argv_json"])[-1], "हिंदी🙂")
        with self.assertRaisesRegex(client.ClientError, "USE_FILE_TRANSFER"):
            client.prepare(["🙂" * 4096] * 3, now=self.model.now)
        with self.assertRaisesRegex(client.ClientError, "INVALID_UNICODE"):
            client.prepare(["\ud800"], now=self.model.now)

    def test_finished_output_is_drained_in_bounded_pages(self):
        self.enqueue()
        for index in range(6):
            self.model.chunk(self.job, index, "piece " + str(index))
        self.model.update(self.job, "completed", exit_code=0)
        first = self.status(limit=2)
        self.assertEqual(first["status"], "COMPLETED_OUTPUT_PENDING")
        self.assertEqual(first["state"]["cursor"], 1)
        self.assertTrue(first["has_more"])
        second = self.status(state=first["state"], limit=2)
        self.assertEqual([row["seq"] for row in second["chunks"]], [2, 3])
        final = self.status(state=second["state"], limit=2)
        self.assertEqual(final["status"], "COMPLETED")
        self.assertTrue(final["command_succeeded"])
        self.assertTrue(final["output_complete"])
        self.assertFalse(final["has_more"])
        self.assertEqual(final["state"]["cursor"], 5)

    def test_malformed_or_truncated_response_never_advances_saved_cursor(self):
        self.enqueue()
        self.model.chunk(self.job, 0, "first")
        saved = client.initial_state(self.job)
        original = copy.deepcopy(saved)
        valid = self.model.run(client.status_plan(self.job, MACHINE, GENERATION))
        mutations = [json.dumps(valid)[:-8]]
        bad_shape = copy.deepcopy(valid)
        bad_shape["result"]["results"][-1]["rows"][0].append("extra")
        mutations.append(bad_shape)
        wrong_seq = copy.deepcopy(valid)
        wrong_seq["result"]["results"][-1]["rows"][0][0] = 2
        mutations.append(wrong_seq)
        for response in mutations:
            with self.subTest(response_type=type(response).__name__), self.assertRaises(client.ClientError):
                client.interpret(self.job, response, state=saved)
            self.assertEqual(saved, original)

    def test_provider_errors_and_invalid_result_items_are_fixed_diagnostics(self):
        response = self.model.run(client.enqueue_plan(self.job, MACHINE, GENERATION))
        saved = client.initial_state(self.job)
        original = copy.deepcopy(saved)
        mutations = []
        with_errors = copy.deepcopy(response)
        with_errors["errors"] = [{"message": "provider rejected query"}]
        mutations.append((with_errors, "QUERY_RESPONSE_UNCONFIRMED"))
        with_result_error = copy.deepcopy(response)
        with_result_error["result"]["error"] = "partial query failure"
        mutations.append((with_result_error, "QUERY_RESPONSE_UNCONFIRMED"))
        for index in range(len(response["result"]["results"])):
            bad_item = copy.deepcopy(response)
            bad_item["result"]["results"][index] = None
            mutations.append((bad_item, "RESPONSE_SHAPE_MISMATCH"))
        for value, code in mutations:
            with self.subTest(code=code), self.assertRaisesRegex(client.ClientError, code):
                client.interpret(self.job, value, kind="enqueue", state=saved)
            self.assertEqual(saved, original)

    def test_finished_history_mismatch_refuses_but_running_snapshot_can_advance(self):
        self.enqueue()
        self.model.chunk(self.job, 0, "before metadata")
        self.model.update(self.job, "running")
        response = self.model.run(client.status_plan(self.job, MACHINE, GENERATION))
        response["result"]["results"][-1]["rows"].append([1, "stdout", "arrived after metadata", self.model.now])
        observed = client.interpret(self.job, response)
        self.assertEqual(observed["state"]["cursor"], 1)
        self.assertFalse(observed["output_complete"])
        self.model.update(self.job, "completed", exit_code=0)
        beyond_tail = self.model.run(client.status_plan(self.job, MACHINE, GENERATION, cursor=50))
        with self.assertRaisesRegex(client.ClientError, "OUTPUT_HISTORY_CHANGED"):
            client.interpret(self.job, beyond_tail, cursor=50)
        terminal = self.model.run(client.status_plan(self.job, MACHINE, GENERATION))
        terminal["result"]["results"][-1]["rows"].append([1, "stdout", "impossible after completion", self.model.now])
        with self.assertRaisesRegex(client.ClientError, "OUTPUT_HISTORY_CHANGED"):
            client.interpret(self.job, terminal)

    def test_connector_adapter_and_truncation_marker_preserve_unconfirmed_output(self):
        self.enqueue()
        self.model.chunk(self.job, 0, "\n[AARIS_OUTPUT_LIMIT_")
        self.model.db.execute("UPDATE chunks SET kind='stderr'")
        self.model.chunk(self.job, 1, "REACHED]\n", "stderr")
        self.model.update(self.job, "completed", exit_code=0)
        response = self.model.run(client.status_plan(self.job, MACHINE, GENERATION))
        wrapped = {"content": [{"type": "text", "text": json.dumps(response)}], "isError": False}
        result = client.interpret(self.job, wrapped)
        self.assertTrue(result["state"]["output_truncated"])
        self.assertFalse(result["output_complete"])
        self.assertIn("OUTPUT_TRUNCATED", result["status"])

    def test_progress_witness_survives_fragmented_records_and_pages(self):
        job = client.prepare(["true"], job_id="progress_job", now=self.model.now, progress=True)
        self.enqueue(job)
        self.model.update(job, "running")
        marker = client.PROGRESS_PREFIX + json.dumps({"schema": 1, "nonce": job["progress_nonce"],
                 "event": "STARTED", "at": self.model.now, "pid": 123}) + "\n"
        self.model.chunk(job, 0, marker[:30], "stderr")
        self.model.chunk(job, 1, marker[30:], "stderr")
        first = self.status(job, limit=1)
        self.assertEqual(first["status"], "RUNNING_CLAIMED")
        second = self.status(job, state=first["state"], limit=1)
        self.assertEqual(second["status"], "RUNNING_WITNESSED")
        self.assertEqual(second["progress_events"][0]["event"], "STARTED")

    def test_backend_failure_and_false_completion_cannot_claim_success(self):
        self.enqueue()
        self.model.update(self.job, "failed", exit_code=7)
        self.assertEqual(self.status()["status"], "FAILED")
        self.assertFalse(self.status()["command_succeeded"])
        self.model.update(self.job, "completed", exit_code=None)
        self.assertEqual(self.status()["status"], "OUTCOME_UNCONFIRMED")


class ProcessTests(unittest.TestCase):
    def run_job(self, job, cwd=None):
        return subprocess.run(json.loads(job["argv_json"]), cwd=cwd, stdin=subprocess.DEVNULL,
                              capture_output=True, text=True, timeout=5)

    def test_split_python_source_over4096_is_one_verified_program(self):
        source = "# coding: latin-1\n# " + "reviewed comment " * 400 + "\nimport os,sys\nprint(os.getcwd())\nprint(sys.argv)\nprint('café')\n"
        with tempfile.TemporaryDirectory() as directory:
            job = client.prepare(python_source=source, script_args=["one argument", "हिंदी"])
            self.assertGreater(len(source), 4096)
            argv = json.loads(job["argv_json"])
            self.assertTrue(all(len(argument) <= 4096 for argument in argv))
            result = self.run_job(job, directory)
        self.assertEqual(result.returncode, 0)
        self.assertIn(directory, result.stdout)
        self.assertIn("one argument", result.stdout)
        self.assertIn("हिंदी", result.stdout)
        self.assertIn("café", result.stdout)
        argv[5] += "# changed"
        failed = subprocess.run(argv, capture_output=True, text=True, timeout=5)
        self.assertNotEqual(failed.returncode, 0)
        self.assertIn("AARIS_PYTHON_SOURCE_MISMATCH", failed.stderr)
        self.assertEqual(failed.stdout, "")

    def test_progress_preserves_stdout_stderr_exit_and_same_process_group(self):
        source = "import os,sys\nprint('child stdout')\nprint('child stderr',file=sys.stderr)\nprint(os.getpgrp())\nraise SystemExit(7)\n"
        job = client.prepare(python_source=source, progress=True)
        result = self.run_job(job)
        self.assertEqual(result.returncode, 7)
        self.assertIn("child stdout", result.stdout)
        self.assertIn("child stderr", result.stderr)
        self.assertEqual(int(result.stdout.splitlines()[-1]), os.getpgrp())
        records = [json.loads(line[len(client.PROGRESS_PREFIX):]) for line in result.stderr.splitlines()
                   if line.startswith(client.PROGRESS_PREFIX)]
        self.assertEqual([record["event"] for record in records], ["STARTED", "EXIT"])
        self.assertEqual(records[-1]["exit_code"], 7)

    def test_quiet_child_has_bounded_alive_progress_and_closed_stdin(self):
        self.assertEqual(client.PROGRESS_INTERVAL_SECONDS, 15)
        with patch.object(client, "PROGRESS_INTERVAL_SECONDS", 0.04):
            job = client.prepare(python_source="import sys,time\nassert sys.stdin.read()==''\ntime.sleep(0.14)\n", progress=True)
        result = self.run_job(job)
        self.assertEqual(result.returncode, 0)
        records = [json.loads(line[len(client.PROGRESS_PREFIX):]) for line in result.stderr.splitlines()
                   if line.startswith(client.PROGRESS_PREFIX)]
        self.assertEqual(records[0]["event"], "STARTED")
        self.assertIn("ALIVE", [record["event"] for record in records])
        self.assertEqual(records[-1]["event"], "EXIT")
        self.assertTrue(all(len(json.dumps(record)) < 1024 for record in records))

    @unittest.skipUnless(os.name == "posix", "POSIX signal exit semantics")
    def test_progress_returns_actual_signal_exit(self):
        job = client.prepare(python_source="import os,signal\nos.kill(os.getpid(),signal.SIGTERM)\n", progress=True)
        result = self.run_job(job)
        self.assertEqual(result.returncode, -signal.SIGTERM)

    def test_large_source_explicitly_uses_file_transfer(self):
        with self.assertRaisesRegex(client.ClientError, "USE_FILE_TRANSFER"):
            client.prepare(python_source="#" + "x" * (24 * 1024))

    def test_cli_roundtrip_private_files_and_fixed_failure(self):
        with tempfile.TemporaryDirectory() as directory:
            request = Path(directory) / "input.json"
            result = Path(directory) / "job.json"
            request.write_text(json.dumps({"argv": ["printf", "%s", "literal $(not-shell)"]}))
            command = [sys.executable, str(Path(client.__file__)), "prepare", "--input", str(request), "--output", str(result)]
            run = subprocess.run(command, capture_output=True, text=True, timeout=5)
            self.assertEqual(run.returncode, 0, run.stderr)
            self.assertEqual(result.stat().st_mode & 0o777, 0o600)
            client.validate_job(json.loads(result.read_text()))
            request.write_text('{"argv":["private-invalid-input"],"max_seconds":true}')
            run = subprocess.run(command, capture_output=True, text=True, timeout=5)
            self.assertEqual(run.returncode, 2)
            self.assertEqual(json.loads(run.stderr), {"error": "INVALID_RUNTIME"})
            self.assertNotIn("private-invalid-input", run.stderr)


if __name__ == "__main__":
    unittest.main()
