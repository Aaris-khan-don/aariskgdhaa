#!/usr/bin/env python3
"""Private, offline command plans for the existing Turbo query/v2 protocol.

This module never connects, authenticates, selects a machine or retries a job.
The owner must freshly discover the selected registry target before supplying
its machine and generation. Machine-local SQL guards cannot atomically lock a
different registry Durable Object. Keep plans, command text and responses private.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import sys
import tempfile
import time

MAX_JOB_BYTES = 48 * 1024  # Headroom below the agent's 65536-byte next-response read.
MAX_RESPONSE_BYTES = 512 * 1024
MAX_INPUT_BYTES = 1024 * 1024
PROGRESS_INTERVAL_SECONDS = 15
PROGRESS_PREFIX = "AARIS_TERMINAL_PROGRESS="
JOB_KEYS = {"schema", "id", "argv_json", "cwd", "max_seconds", "expires_at", "progress_nonce", "fingerprint"}
JOB_FIELDS = ("id", "argv_json", "cwd", "max_seconds", "expires_at")
ID_RE = re.compile(r"[A-Za-z0-9_-]{1,128}\Z")
MACHINE_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{2,119}\Z")


class ClientError(ValueError):
    """Fixed diagnostic category; never includes command text or provider bodies."""


def _integer(value, low, high, code):
    if type(value) is not int or not low <= value <= high:
        raise ClientError(code)
    return value


def _json(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"))


def _utf8(text):
    try:
        return text.encode("utf-8")
    except UnicodeError:
        raise ClientError("INVALID_UNICODE") from None


def _argv(argv):
    if (not isinstance(argv, list) or not 1 <= len(argv) <= 64
            or any(not isinstance(a, str) or not a or "\0" in a for a in argv)):
        raise ClientError("INVALID_ARGV")
    if any(len(a) > 4096 for a in argv) or sum(map(len, argv)) > 16384:
        raise ClientError("USE_FILE_TRANSFER")
    for argument in argv:
        _utf8(argument)


def _cwd(value):
    if (not isinstance(value, str) or "\0" in value
            or (value != "/workspaces" and not value.startswith("/workspaces/"))
            or any(part in ("", ".", "..") for part in value.split("/")[1:])):
        raise ClientError("INVALID_WORKSPACE_PATH")
    _utf8(value)
    return value  # The remote agent additionally verifies existence and realpath.


PYTHON_LOADER = """import hashlib,sys
n=int(sys.argv[1]); source=''.join(sys.argv[3:3+n]).encode('utf-8')
if hashlib.sha256(source).hexdigest()!=sys.argv[2]: raise SystemExit('AARIS_PYTHON_SOURCE_MISMATCH')
sys.argv=['-c']+sys.argv[3+n:]
exec(compile(source.decode('utf-8'),'<aaris-reviewed-python>','exec'),{'__name__':'__main__','__file__':'<aaris-reviewed-python>'})
"""


def _progress_program():
    # No new session/group: the agent can terminate the wrapper and descendants
    # together. STARTED follows Popen, and ALIVE follows an actual wait timeout.
    return """import json,os,subprocess,sys,time
nonce=sys.argv[1]
def emit(event,**data):
 data.update(schema=1,nonce=nonce,event=event,at=int(time.time()))
 sys.stderr.write('\\nAARIS_TERMINAL_PROGRESS='+json.dumps(data,separators=(',',':'))+'\\n');sys.stderr.flush()
began=time.monotonic()
try: child=subprocess.Popen(sys.argv[2:],stdin=subprocess.DEVNULL,close_fds=True)
except OSError:
 emit('SPAWN_FAILED');raise SystemExit(127)
emit('STARTED',pid=child.pid)
while True:
 try: code=child.wait(timeout=INTERVAL);break
 except subprocess.TimeoutExpired: emit('ALIVE',pid=child.pid,elapsed_seconds=int(time.monotonic()-began))
emit('EXIT',pid=child.pid,exit_code=code)
if code<0: os.kill(os.getpid(),-code)
raise SystemExit(code)
""".replace("INTERVAL", repr(PROGRESS_INTERVAL_SECONDS))


def _fingerprint(job):
    values = {key: job[key] for key in JOB_KEYS - {"fingerprint"}}
    return hashlib.sha256(_utf8(_json(values))).hexdigest()


def validate_job(job):
    if not isinstance(job, dict) or set(job) != JOB_KEYS or type(job["schema"]) is not int or job["schema"] != 1:
        raise ClientError("INVALID_JOB_DOCUMENT")
    if not isinstance(job["id"], str) or not ID_RE.fullmatch(job["id"]):
        raise ClientError("INVALID_JOB_ID")
    if not isinstance(job["argv_json"], str):
        raise ClientError("INVALID_ARGV")
    try:
        argv = json.loads(job["argv_json"])
    except (ValueError, RecursionError):
        raise ClientError("INVALID_ARGV") from None
    _argv(argv)
    if _json(argv) != job["argv_json"]:
        raise ClientError("NONCANONICAL_ARGV")
    _cwd(job["cwd"])
    _integer(job["max_seconds"], 1, 3600, "INVALID_RUNTIME")
    _integer(job["expires_at"], 1, 2 ** 53 - 1, "INVALID_EXPIRY")
    nonce = job["progress_nonce"]
    if nonce is not None and (not isinstance(nonce, str) or not re.fullmatch(r"[0-9a-f]{32}", nonce)):
        raise ClientError("INVALID_PROGRESS_NONCE")
    wire = {key: job[key] for key in JOB_FIELDS}
    if len(_utf8(_json({"job": wire}))) > MAX_JOB_BYTES:
        raise ClientError("USE_FILE_TRANSFER")
    if job["fingerprint"] != _fingerprint(job):
        raise ClientError("JOB_DOCUMENT_CHANGED")
    return job


def prepare(argv=None, *, python_source=None, script_args=None, job_id=None,
            cwd="/workspaces", max_seconds=120, expires_at=None, now=None,
            queue_ttl=600, progress=False):
    """Prepare once and retain this document, including its absolute expiry.

    Large Python text is split only for transport, then checksum-verified and
    compiled as one source. Larger jobs must use the separate file-transfer path.
    """
    if (argv is None) == (python_source is None) or type(progress) is not bool:
        raise ClientError("CHOOSE_ARGV_OR_PYTHON")
    _cwd(cwd)
    _integer(max_seconds, 1, 3600, "INVALID_RUNTIME")
    if python_source is not None:
        if not isinstance(python_source, str) or not python_source or "\0" in python_source:
            raise ClientError("INVALID_PYTHON_SOURCE")
        if len(python_source) > 16384:
            raise ClientError("USE_FILE_TRANSFER")
        source_bytes = _utf8(python_source)
        try:
            compile(python_source, "<aaris-reviewed-python>", "exec")
        except (SyntaxError, ValueError):
            raise ClientError("INVALID_PYTHON_SOURCE") from None
        extra = [] if script_args is None else script_args
        if extra:
            _argv(extra)
        elif not isinstance(extra, list):
            raise ClientError("INVALID_SCRIPT_ARGS")
        pieces = [python_source[n:n + 3500] for n in range(0, len(python_source), 3500)]
        argv = ["python3", "-c", PYTHON_LOADER, str(len(pieces)), hashlib.sha256(source_bytes).hexdigest(), *pieces, *extra]
    elif script_args is not None:
        raise ClientError("SCRIPT_ARGS_REQUIRE_PYTHON")
    _argv(argv)
    nonce = secrets.token_hex(16) if progress else None
    if progress:
        argv = ["python3", "-u", "-c", _progress_program(), nonce, *argv]
    _argv(argv)
    instant = int(time.time()) if now is None else _integer(now, 1, 2 ** 53 - 1, "INVALID_TIME")
    _integer(queue_ttl, 1, 3600, "INVALID_QUEUE_TTL")
    expiry = instant + queue_ttl if expires_at is None else expires_at
    _integer(expiry, instant + 1, instant + 3600, "INVALID_EXPIRY")
    job = {"schema": 1, "id": "job_" + secrets.token_hex(16) if job_id is None else job_id, "argv_json": _json(argv),
           "cwd": cwd, "max_seconds": max_seconds, "expires_at": expiry, "progress_nonce": nonce}
    job["fingerprint"] = _fingerprint(job)
    return validate_job(job)


# All interpolated SQL below is fixed source. User values are bound parameters.
# query/v2 binds JSON numbers as SQLite REAL; normalize validated integer inputs
# before comparing the generation's canonical text stored in config.
READINESS = """WITH expected(machine,generation,max_pending) AS (VALUES(?,CAST(? AS INTEGER),CAST(? AS INTEGER))),
settings AS (SELECT
 COALESCE((SELECT CASE WHEN json_valid(value) THEN value ELSE '{}' END FROM config WHERE key='agent_transaction'),'{}') AS tx,
 COALESCE((SELECT value FROM config WHERE key='agent_generation'),'') AS actual_generation,
 CAST(COALESCE((SELECT value FROM config WHERE key='last_seen'),'0') AS INTEGER) AS last_seen,
 COALESCE((SELECT value FROM config WHERE key='dispatch_pause'),'')<>'' AS dispatch_paused,
 COALESCE((SELECT value FROM config WHERE key='handoff_pause'),'')<>'' AS handoff_paused),
counts AS (SELECT
 COUNT(CASE WHEN status='running' THEN 1 END) AS running_count,
 COUNT(CASE WHEN status='queued' AND expires_at>unixepoch() THEN 1 END) AS queued_count FROM commands WHERE status IN ('queued','running')),
facts AS (SELECT unixepoch() AS now,last_seen,dispatch_paused,handoff_paused,
 json_extract(tx,'$.state') AS transaction_state,json_extract(tx,'$.machine') AS transaction_machine,
 json_extract(tx,'$.generation') AS transaction_generation,actual_generation,
 expected.machine AS expected_machine,expected.generation AS expected_generation,
 running_count,queued_count,running_count+queued_count AS pending_count,max_pending
 FROM settings,counts,expected),
decision AS (SELECT *, CASE
 WHEN COALESCE(transaction_state,'')<>'ready' THEN 'TRANSACTION_NOT_READY'
 WHEN COALESCE(transaction_machine,'')<>expected_machine THEN 'MACHINE_MISMATCH'
 WHEN COALESCE(transaction_generation,-1)<>expected_generation OR actual_generation<>CAST(expected_generation AS TEXT) THEN 'GENERATION_MISMATCH'
 WHEN dispatch_paused OR handoff_paused THEN 'PAUSED'
 WHEN last_seen<now-90 OR last_seen>now+5 THEN 'OFFLINE'
 WHEN pending_count>=max_pending THEN 'QUEUE_CAPACITY'
 ELSE 'READY' END AS reason FROM facts),
readiness AS (SELECT *,reason='READY' AS ready FROM decision)
"""
READY_COLUMNS = ("now", "last_seen", "dispatch_paused", "handoff_paused", "transaction_state", "transaction_machine",
                 "transaction_generation", "actual_generation", "expected_machine", "expected_generation",
                 "running_count", "queued_count", "pending_count", "max_pending", "reason", "ready")
JOB_COLUMNS = (*JOB_FIELDS, "status", "created_at", "started_at", "finished_at", "exit_code", "error", "max_seq")
CHUNK_COLUMNS = ("seq", "kind", "text", "ts")


def _target(machine, generation, max_pending):
    if not isinstance(machine, str) or not MACHINE_RE.fullmatch(machine):
        raise ClientError("INVALID_MACHINE")
    _integer(generation, 1, 2 ** 31 - 1, "INVALID_GENERATION")
    _integer(max_pending, 1, 32, "INVALID_BACKLOG_LIMIT")
    return [machine, generation, max_pending]


def _read_queries(job, machine, generation, cursor, limit, max_pending):
    params = _target(machine, generation, max_pending)
    _integer(cursor, -1, 2 ** 53 - 1, "INVALID_CURSOR")
    _integer(limit, 1, 8, "INVALID_CHUNK_LIMIT")
    return [
        {"sql": READINESS + "SELECT " + ",".join(READY_COLUMNS) + " FROM readiness", "params": params},
        {"sql": "SELECT " + ",".join(JOB_COLUMNS[:-1]) + ","
                "(SELECT COALESCE(MAX(seq),-1) FROM chunks WHERE command_id=?) AS max_seq FROM commands WHERE id=?",
         "params": [job["id"], job["id"]]},
        {"sql": "SELECT seq,kind,text,ts FROM chunks WHERE command_id=? AND seq>? ORDER BY seq LIMIT ?",
         "params": [job["id"], cursor, limit + 1]},
    ]


def enqueue_plan(job, machine, generation, *, max_pending=8, cursor=-1, limit=4):
    """Return one private query/v2 body. Same-ID writes never replace a row.

    After an uncertain transport response, inspect status using this exact job.
    Do not generate a new ID or expiry to replay effects. Server retention and
    external writes prevent any universal exactly-once guarantee.
    """
    validate_job(job)
    params = _target(machine, generation, max_pending)
    insert = {"sql": READINESS + "INSERT OR IGNORE INTO commands(id,argv_json,cwd,max_seconds,expires_at,status) "
              "SELECT ?,?,?,?,?,'queued' FROM readiness WHERE ready=1 AND ?>unixepoch() AND ?<=unixepoch()+3600 "
              "AND NOT EXISTS(SELECT 1 FROM commands WHERE id=?)",
              "params": [*params, *(job[key] for key in JOB_FIELDS), job["expires_at"], job["expires_at"], job["id"]]}
    return {"durable_object_name": "machine:" + machine, "jurisdiction": "none", "queries": [
        insert, {"sql": "SELECT changes() AS inserted"},
        *_read_queries(job, machine, generation, cursor, limit, max_pending)]}


def status_plan(job, machine, generation, *, cursor=-1, limit=4, max_pending=8):
    validate_job(job)
    return {"durable_object_name": "machine:" + machine, "jurisdiction": "none",
            "queries": _read_queries(job, machine, generation, cursor, limit, max_pending)}


def parse_response(response):
    """Adapt Cloudflare's envelope or the connector's one-text-block wrapper.

    An invalid/truncated response raises before the caller can advance a cursor.
    """
    for _ in range(3):
        if isinstance(response, str):
            if len(_utf8(response)) > MAX_RESPONSE_BYTES:
                raise ClientError("RESPONSE_TOO_LARGE")
            try:
                response = json.loads(response)
            except (ValueError, RecursionError):
                raise ClientError("RESPONSE_INVALID_OR_TRUNCATED") from None
            continue
        if isinstance(response, dict) and "content" in response:
            content = response["content"]
            if (response.get("isError") or not isinstance(content, list) or len(content) != 1
                    or not isinstance(content[0], dict) or content[0].get("type") != "text"):
                raise ClientError("CONNECTOR_RESPONSE_UNCONFIRMED")
            response = content[0].get("text")
            continue
        break
    if (not isinstance(response, dict) or response.get("success") is not True or response.get("errors")
            or not isinstance(response.get("result"), dict)
            or response["result"].get("error")
            or not isinstance(response["result"].get("results"), list)):
        raise ClientError("QUERY_RESPONSE_UNCONFIRMED")
    if any(not isinstance(result, dict) for result in response["result"]["results"]):
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    if len(_utf8(_json(response))) > MAX_RESPONSE_BYTES:
        raise ClientError("RESPONSE_TOO_LARGE")
    return response["result"]["results"]


def _rows(result, columns, maximum):
    if (not isinstance(result, dict) or result.get("columns") != list(columns)
            or not isinstance(result.get("rows"), list) or len(result["rows"]) > maximum):
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    if any(not isinstance(row, list) or len(row) != len(columns) for row in result["rows"]):
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    return [dict(zip(columns, row)) for row in result["rows"]]


def initial_state(job):
    validate_job(job)
    return {"schema": 1, "fingerprint": job["fingerprint"], "cursor": -1, "stderr_tail": "",
            "witnessed_started": False, "last_progress_at": None, "observed_exit_code": None,
            "output_truncated": False, "last_output_at": None}


def _state(job, state, cursor):
    if state is not None and not isinstance(state, dict):
        raise ClientError("INVALID_STATE")
    result = initial_state(job) if state is None else dict(state)
    expected = initial_state(job)
    if (set(result) != set(expected) or type(result["schema"]) is not int
            or result["schema"] != 1 or result["fingerprint"] != job["fingerprint"]):
        raise ClientError("STATE_JOB_MISMATCH")
    _integer(result["cursor"], -1, 2 ** 53 - 1, "INVALID_CURSOR")
    if cursor is not None:
        _integer(cursor, -1, 2 ** 53 - 1, "INVALID_CURSOR")
        if state is not None and result["cursor"] != cursor:
            raise ClientError("STATE_CURSOR_MISMATCH")
        result["cursor"] = cursor
    if (not isinstance(result["stderr_tail"], str) or len(result["stderr_tail"]) > 2048
            or type(result["witnessed_started"]) is not bool or type(result["output_truncated"]) is not bool):
        raise ClientError("INVALID_STATE")
    for key in ("last_progress_at", "last_output_at"):
        if result[key] is not None:
            _integer(result[key], 0, 2 ** 53 - 1, "INVALID_STATE")
    if result["observed_exit_code"] is not None:
        _integer(result["observed_exit_code"], -255, 255, "INVALID_STATE")
    return result


def _consume_progress(job, state, chunk):
    if chunk["kind"] != "stderr":
        return []
    text = state["stderr_tail"] + chunk["text"]
    lines = text.split("\n")
    state["stderr_tail"] = lines.pop()[-2048:]
    events = []
    for line in lines:
        if line == "[AARIS_OUTPUT_LIMIT_REACHED]":
            state["output_truncated"] = True
        if not job["progress_nonce"] or not line.startswith(PROGRESS_PREFIX) or len(line) > 1024:
            continue
        try:
            record = json.loads(line[len(PROGRESS_PREFIX):])
        except ValueError:
            continue
        if (not isinstance(record, dict) or type(record.get("schema")) is not int or record.get("schema") != 1
                or record.get("nonce") != job["progress_nonce"]
                or record.get("event") not in ("STARTED", "ALIVE", "EXIT", "SPAWN_FAILED")
                or type(record.get("at")) is not int or not 0 <= record["at"] < 2 ** 53):
            continue
        event = record["event"]
        fields = {"schema", "nonce", "event", "at"}
        if event != "SPAWN_FAILED":
            fields.add("pid")
        if event == "EXIT":
            fields.add("exit_code")
        if event == "ALIVE":
            fields.add("elapsed_seconds")
            if type(record.get("elapsed_seconds")) is not int or not 0 <= record["elapsed_seconds"] < 2 ** 31:
                continue
        if set(record) != fields:
            continue
        if event != "SPAWN_FAILED" and (type(record.get("pid")) is not int or record["pid"] <= 0):
            continue
        if event == "EXIT" and (type(record.get("exit_code")) is not int or not -255 <= record["exit_code"] <= 255):
            continue
        state["last_progress_at"] = record["at"]
        if event in ("STARTED", "ALIVE", "EXIT"):
            state["witnessed_started"] = True
        if event == "EXIT":
            state["observed_exit_code"] = record["exit_code"]
        events.append({k: record[k] for k in ("event", "at", "pid", "exit_code", "elapsed_seconds") if k in record})
    return events


def interpret(job, response, *, kind="status", state=None, cursor=None, limit=4):
    validate_job(job)
    _integer(limit, 1, 8, "INVALID_CHUNK_LIMIT")
    current = _state(job, state, cursor)
    results = parse_response(response)
    if kind not in ("status", "enqueue") or len(results) != (5 if kind == "enqueue" else 3):
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    inserted = None
    if kind == "enqueue":
        if results[0].get("columns") != [] or results[0].get("rows") != []:
            raise ClientError("RESPONSE_SHAPE_MISMATCH")
        changes = _rows(results[1], ("inserted",), 1)
        if len(changes) != 1 or type(changes[0]["inserted"]) is not int or changes[0]["inserted"] not in (0, 1):
            raise ClientError("RESPONSE_SHAPE_MISMATCH")
        inserted = changes[0]["inserted"] == 1
        results = results[2:]
    readiness = _rows(results[0], READY_COLUMNS, 1)
    if len(readiness) != 1:
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    ready = readiness[0]
    for key in ("now", "last_seen", "running_count", "queued_count", "pending_count", "max_pending"):
        _integer(ready[key], 0, 2 ** 53 - 1, "RESPONSE_SHAPE_MISMATCH")
    for key in ("ready", "dispatch_paused", "handoff_paused"):
        if type(ready[key]) is not int or ready[key] not in (0, 1):
            raise ClientError("RESPONSE_SHAPE_MISMATCH")
    if ready["reason"] not in ("READY", "TRANSACTION_NOT_READY", "MACHINE_MISMATCH", "GENERATION_MISMATCH", "PAUSED", "OFFLINE", "QUEUE_CAPACITY"):
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    records = _rows(results[1], JOB_COLUMNS, 1)
    chunks = _rows(results[2], CHUNK_COLUMNS, limit + 1)
    previous_seq = current["cursor"]
    for chunk in chunks:
        _integer(chunk["seq"], previous_seq + 1, previous_seq + 1, "OUTPUT_CURSOR_MISMATCH")
        _integer(chunk["ts"], 0, 2 ** 53 - 1, "RESPONSE_SHAPE_MISMATCH")
        if chunk["kind"] not in ("stdout", "stderr") or not isinstance(chunk["text"], str) or len(chunk["text"]) > 8192:
            raise ClientError("RESPONSE_SHAPE_MISMATCH")
        _utf8(chunk["text"])
        previous_seq = chunk["seq"]
    record = records[0] if records else None
    if record:
        if any(record[key] != job[key] for key in JOB_FIELDS):
            raise ClientError("JOB_ID_PAYLOAD_MISMATCH")
        if record["status"] not in ("queued", "running", "completed", "failed", "outcome_unknown", "abandoned_queued"):
            raise ClientError("UNKNOWN_JOB_STATUS")
        _integer(record["max_seq"], -1, 2 ** 53 - 1, "RESPONSE_SHAPE_MISMATCH")
        if (record["max_seq"] < current["cursor"] or
                (record["status"] in ("completed", "failed") and chunks and record["max_seq"] < chunks[-1]["seq"])):
            raise ClientError("OUTPUT_HISTORY_CHANGED")
        for key in ("created_at", "started_at", "finished_at"):
            if record[key] is not None:
                _integer(record[key], 0, 2 ** 53 - 1, "RESPONSE_SHAPE_MISMATCH")
        if record["exit_code"] is not None:
            _integer(record["exit_code"], -255, 255, "RESPONSE_SHAPE_MISMATCH")
        if not isinstance(record["error"], (str, type(None))) or len(record["error"] or "") > 100:
            raise ClientError("RESPONSE_SHAPE_MISMATCH")
    elif chunks or inserted:
        raise ClientError("RESPONSE_SHAPE_MISMATCH")
    consumed, events = chunks[:limit], []
    for chunk in consumed:
        events += _consume_progress(job, current, chunk)
        current["cursor"] = chunk["seq"]
        current["last_output_at"] = chunk["ts"]
    has_more = len(chunks) > limit or bool(record and current["cursor"] < record["max_seq"])
    terminal = bool(record and record["status"] in ("completed", "failed"))
    output_complete = terminal and not has_more and not current["output_truncated"] and record["error"] != "agent_lease_expired"
    success = bool(record and record["status"] == "completed" and record["exit_code"] == 0
                   and record["finished_at"] is not None and record["started_at"] is not None and not record["error"])
    if not record:
        status = "NOT_FOUND_RECONCILE" if kind == "status" else ("QUEUE_EXPIRED" if job["expires_at"] <= ready["now"] else
                 "ENQUEUE_UNCONFIRMED" if ready["reason"] == "READY" else ready["reason"])
    elif record["status"] == "outcome_unknown":
        # An explicit cross-host detachment preserves an unknown old outcome.
        # It is neither successful completion nor permission to replay a job.
        status = "OUTCOME_UNCONFIRMED"
    elif record["status"] == "abandoned_queued":
        status = "ABANDONED_NOT_EXECUTED"
    elif record["error"] == "agent_lease_expired":
        status = "LEASE_EXPIRED_UNCONFIRMED"
    elif record["status"] == "queued":
        status = "QUEUE_EXPIRED" if record["expires_at"] <= ready["now"] else (
            "QUEUED_" + ready["reason"] if ready["reason"] != "READY" else
            "QUEUED_CAPACITY" if ready["running_count"] >= 2 else "QUEUED_LIVE")
    elif record["status"] == "running":
        status = "RUNNING_OVERDUE_UNCONFIRMED" if (record["started_at"] is None or
            record["started_at"] + record["max_seconds"] + 90 < ready["now"]) else (
            "RUNNING_WITNESSED" if current["witnessed_started"] else "RUNNING_CLAIMED")
    elif success:
        status = "COMPLETED" if output_complete else "COMPLETED_OUTPUT_PENDING"
    else:
        status = "FAILED" if record["status"] == "failed" else "OUTCOME_UNCONFIRMED"
    if current["output_truncated"] and terminal:
        status += "_OUTPUT_TRUNCATED"
    if (terminal and current["observed_exit_code"] is not None
            and current["observed_exit_code"] != record["exit_code"]):
        status = "EXIT_REPORT_CONFLICT"
        success = False
    next_action = ("READ_MORE" if has_more else
                   "DONE" if status in ("COMPLETED", "FAILED") and output_complete else
                   "WAIT_BOUNDED" if status in ("QUEUED_LIVE", "QUEUED_CAPACITY", "RUNNING_CLAIMED", "RUNNING_WITNESSED") else
                   "RECONCILE")
    return {"job_id": job["id"], "status": status, "inserted": inserted,
            "reconciled_existing": kind == "enqueue" and inserted is False and record is not None,
            "command_succeeded": success, "output_complete": output_complete,
            "has_more": has_more, "last_output_at": current["last_output_at"],
            "witnessed_started": current["witnessed_started"], "progress_events": events,
            "backend_status": record["status"] if record else None,
            "exit_code": record["exit_code"] if record else None,
            "error": record["error"] if record else None,
            "readiness": ready["reason"], "heartbeat_age_seconds": ready["now"] - ready["last_seen"],
            "chunks": consumed, "state": current,
            "next_action": next_action}


def _read_input(path):
    if path == "-":
        raw = sys.stdin.buffer.read(MAX_INPUT_BYTES + 1)
    else:
        with open(path, "rb") as stream:
            raw = stream.read(MAX_INPUT_BYTES + 1)
    if len(raw) > MAX_INPUT_BYTES:
        raise ClientError("INPUT_TOO_LARGE")
    try:
        result = json.loads(raw)
    except (ValueError, UnicodeError, RecursionError):
        raise ClientError("INVALID_INPUT_JSON") from None
    if not isinstance(result, dict):
        raise ClientError("INVALID_INPUT_JSON")
    return result


def _write_output(path, value):
    text = json.dumps(value, ensure_ascii=False, sort_keys=True, indent=2) + "\n"
    if path == "-":
        sys.stdout.write(text)
        return
    target = Path(path)
    if target.is_symlink():
        raise ClientError("OUTPUT_SYMLINK_REFUSED")
    fd, temporary = tempfile.mkstemp(prefix=".aaris-terminal-", dir=target.parent)
    try:
        os.fchmod(fd, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            stream.write(text)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, target)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("prepare", "enqueue", "status", "interpret"))
    parser.add_argument("--input", default="-", help="Private JSON input path, or stdin")
    parser.add_argument("--output", default="-", help="Private JSON output path, or stdout")
    args = parser.parse_args(argv)
    try:
        values = _read_input(args.input)
        functions = {"prepare": prepare, "enqueue": enqueue_plan, "status": status_plan, "interpret": interpret}
        result = functions[args.action](**values)
        _write_output(args.output, result)
        return 0
    except ClientError as error:
        print(json.dumps({"error": str(error)}), file=sys.stderr)
    except (OSError, TypeError, UnicodeError, ValueError, RecursionError):
        print(json.dumps({"error": "CLIENT_INPUT_OR_IO_FAILED"}), file=sys.stderr)
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
