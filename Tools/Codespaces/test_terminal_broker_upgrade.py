#!/usr/bin/env python3
"""Offline account, deployment-preservation and lost-response regressions."""
import base64
import copy
from email import policy
from email.parser import BytesParser
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from urllib.parse import parse_qs, urlsplit

import terminal_broker_upgrade as upgrade

ACCOUNT = "a" * 32
SOURCE = "b" * 40
OLD_SOURCE = "c" * 40
OPERATION = "d" * 32
NAMESPACE = "e" * 32
NAMESPACE_RECORD = {"id": NAMESPACE, "script": upgrade.WORKER, "class": "TurboMachine", "use_sqlite": True}
BROKER = "https://aaris-turbo-unity-game-aris.fixture.workers.dev"
SETTINGS = {"compatibility_date": "2026-11-10", "compatibility_flags": [],
    "placement": {}, "usage_model": "standard", "tags": ["preserve"], "tail_consumers": [],
    "observability": {"enabled": True}, "logpush": False,
    "annotations": {"workers/message": "original"}, "bindings": [
        {"type": "plain_text", "name": "AARIS_SOURCE_SHA", "text": OLD_SOURCE},
        {"type": "plain_text", "name": "AARIS_DEPLOY_OPERATION", "text": OPERATION},
        {"type": "plain_text", "name": "CUSTOM_CONFIG", "text": "preserve"},
        {"type": "secret_text", "name": "BROKER_PROBE_HASH"},
        {"type": "secret_text", "name": "WATCH_TOKEN_HASH"},
        {"type": "durable_object_namespace", "name": "MACHINES", "class_name": "TurboMachine", "namespace_id": NAMESPACE},
    ]}


class FakeClient:
    def __init__(self):
        self.settings = copy.deepcopy(SETTINGS)
        self.calls = []
        self.applied = True
        self.lost_response = False
        self.reject = 0
        self.before_put = None
        self.namespaces = [copy.deepcopy(NAMESPACE_RECORD)]
        self.inventory_calls = 0
        self.on_inventory = None
        self.health = {"service": "aaris-turbo", "status": "ready", "transaction_protocol": 1,
            "terminal_control_protocol": 1, "detach_protocol": 1,
            "source_sha": OLD_SOURCE, "deployment_operation": OPERATION}

    def api(self, account, suffix, **kwargs):
        self.calls.append((account, suffix, kwargs))
        if suffix == "/workers/subdomain":
            return {"subdomain": "fixture"}
        if suffix.endswith("/settings"):
            return copy.deepcopy(self.settings)
        if kwargs.get("method") != "PUT":
            raise AssertionError((suffix, kwargs))
        if self.before_put:
            self.before_put()
        if self.reject:
            raise upgrade.UpgradeError("TERMINAL_BROKER_HTTP_FAILED", self.reject)
        message = BytesParser(policy=policy.default).parsebytes(
            ("Content-Type: " + kwargs["content_type"] + "\r\nMIME-Version: 1.0\r\n\r\n").encode() + kwargs["body"])
        parts = {p.get_param("name", header="content-disposition"): p.get_payload(decode=True) for p in message.iter_parts()}
        self.uploaded = parts
        self.metadata = json.loads(parts["metadata"])
        if self.applied:
            old = {b["name"]: b for b in self.settings["bindings"] if b["type"] in self.metadata["keep_bindings"]}
            old.update({b["name"]: b for b in self.metadata["bindings"]})
            self.settings["bindings"] = list(old.values())
            self.settings["annotations"] = self.metadata["annotations"]
        if self.lost_response:
            raise upgrade.UpgradeError("TERMINAL_BROKER_RESPONSE_UNCONFIRMED")
        return {"id": upgrade.WORKER}

    def request(self, url, **kwargs):
        if "/workers/durable_objects/namespaces?" in url:
            self.inventory_calls += 1
            if self.on_inventory:
                self.on_inventory()
            page = int(parse_qs(urlsplit(url).query)["page"][0])
            start = (page - 1) * upgrade.NAMESPACE_PAGE_SIZE
            rows = self.namespaces[start:start + upgrade.NAMESPACE_PAGE_SIZE]
            return {"success": True, "result": copy.deepcopy(rows),
                    "result_info": {"page": page, "per_page": upgrade.NAMESPACE_PAGE_SIZE,
                                    "count": len(rows), "total_count": len(self.namespaces)}}
        if url != BROKER + "/health":
            raise AssertionError(url)
        return self.health

    @property
    def puts(self):
        return [c for c in self.calls if c[2].get("method") == "PUT"]


class UpgradeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.state = Path(self.tmp.name) / "state"
        self.client = FakeClient()
        self.sources = patch.object(upgrade, "source_files", return_value={"worker.mjs": b"worker", "watch_page.mjs": b"viewer"})
        self.sources.start()

    def tearDown(self):
        self.sources.stop()
        self.tmp.cleanup()

    def run_upgrade(self):
        return upgrade.ensure_upgrade(self.client, SOURCE, BROKER, ACCOUNT, self.state)

    def test_upload_intent_precedes_write_and_preserves_bindings_and_settings(self):
        self.client.before_put = lambda: self.assertEqual(upgrade.read_private(self.state / "receipt.json")["state"], "UPLOAD_REQUESTED")
        result = self.run_upgrade()
        self.assertEqual(result["state"], "COMPLETE")
        self.assertEqual(upgrade.preservation_view(self.client.settings), upgrade.preservation_view(SETTINGS))
        self.assertEqual(self.client.metadata["keep_bindings"], ["durable_object_namespace", "plain_text", "secret_text"])
        self.assertEqual(self.client.metadata["bindings"], [{"type": "plain_text", "name": upgrade.RUNTIME_BINDING, "text": SOURCE}])
        self.assertNotIn("migrations", self.client.metadata)
        self.assertEqual(self.client.metadata["exports"], {"TurboMachine": {"type": "durable-object", "storage": "sqlite"}})
        self.assertEqual(self.client.inventory_calls, 3)
        self.assertEqual(result["namespace_sha256"], upgrade.digest(NAMESPACE_RECORD))
        self.assertEqual(set(self.client.uploaded), {"metadata", "worker.mjs", "watch_page.mjs"})
        self.assertEqual((self.state / "receipt.json").stat().st_mode & 0o777, 0o600)

    def test_lost_reply_applied_upload_reconciles_without_repeating_write(self):
        self.client.lost_response = True
        self.assertEqual(self.run_upgrade()["state"], "COMPLETE")
        self.assertEqual(self.run_upgrade()["state"], "COMPLETE")
        self.assertEqual(len(self.client.puts), 1)

    def test_lost_reply_unknown_upload_preserves_intent_and_refuses_replay(self):
        self.client.lost_response = True
        self.client.applied = False
        for _ in range(2):
            with self.assertRaisesRegex(upgrade.UpgradeError, "UPLOAD_OUTCOME_UNCONFIRMED"):
                self.run_upgrade()
        self.assertEqual(len(self.client.puts), 1)
        self.assertEqual(upgrade.read_private(self.state / "receipt.json")["state"], "UPLOAD_REQUESTED")

    def test_definite_permission_rejection_is_reported_and_can_retry_after_correction(self):
        self.client.reject = 403
        with self.assertRaises(upgrade.UpgradeError) as failure:
            self.run_upgrade()
        self.assertEqual(failure.exception.http, 403)
        self.assertEqual(failure.exception.code, "TERMINAL_BROKER_HTTP_FAILED")
        self.assertEqual(upgrade.read_private(self.state / "receipt.json")["state"], "UPLOAD_REJECTED")
        self.client.reject = 0
        self.assertEqual(self.run_upgrade()["state"], "COMPLETE")

    def test_namespace_or_settings_changes_after_unknown_write_cannot_be_adopted(self):
        self.client.lost_response = True
        self.client.applied = False
        with self.assertRaises(upgrade.UpgradeError):
            self.run_upgrade()
        for change in ("namespace", "config"):
            with self.subTest(change=change):
                self.client.settings = copy.deepcopy(SETTINGS)
                for binding in self.client.settings["bindings"]:
                    if change == "namespace" and binding["name"] == "MACHINES":
                        binding["namespace_id"] = "f" * 32
                    if change == "config" and binding["name"] == "CUSTOM_CONFIG":
                        binding["text"] = "changed"
                with self.assertRaisesRegex(upgrade.UpgradeError, "SETTINGS_CHANGED|NAMESPACE_OR_IDENTITY_MISMATCH"):
                    self.run_upgrade()
        self.assertEqual(len(self.client.puts), 1)

    def test_unknown_settings_missing_secret_and_wrong_origin_fail_before_upload(self):
        for change in ("unknown", "secret", "origin"):
            self.client = FakeClient()
            if change == "unknown":
                self.client.settings["new_unreviewed_feature"] = True
            elif change == "secret":
                self.client.settings["bindings"] = [b for b in self.client.settings["bindings"] if b["name"] != "WATCH_TOKEN_HASH"]
            with self.assertRaises(upgrade.UpgradeError):
                upgrade.ensure_upgrade(self.client, SOURCE, BROKER.replace("fixture", "wrong") if change == "origin" else BROKER, ACCOUNT, self.state)
            self.assertEqual(len(self.client.puts), 0)

    def test_health_must_preserve_original_identity_and_all_protocols(self):
        self.run_upgrade()
        for field in ("terminal_control_protocol", "detach_protocol", "source_sha", "deployment_operation"):
            old = self.client.health[field]
            self.client.health[field] = None
            with self.assertRaisesRegex(upgrade.UpgradeError, "EDGE_VERIFICATION_PENDING"):
                self.run_upgrade()
            self.client.health[field] = old
        self.assertEqual(len(self.client.puts), 1)

    def test_declarative_export_requires_exact_owned_sqlite_namespace(self):
        for change in ("missing", "wrong_id", "wrong_script", "wrong_class", "key_value", "extra_owned"):
            self.client = FakeClient()
            if change == "missing":
                self.client.namespaces = []
            elif change == "extra_owned":
                self.client.namespaces.append(dict(NAMESPACE_RECORD, id="f" * 32, **{"class": "AdditionalClass"}))
            else:
                field, value = {"wrong_id": ("id", "f" * 32), "wrong_script": ("script", "another-worker"),
                    "wrong_class": ("class", "AnotherClass"), "key_value": ("use_sqlite", False)}[change]
                self.client.namespaces[0][field] = value
            with self.subTest(change=change), self.assertRaisesRegex(upgrade.UpgradeError, "NAMESPACE_OR_IDENTITY_MISMATCH"):
                self.run_upgrade()
            self.assertFalse(self.client.puts)

    def test_complete_paginated_inventory_allows_other_workers_and_rejects_late_extra_owned_class(self):
        other = [{"id": f"{n:032x}", "script": "another-worker", "class": "Other", "use_sqlite": False}
                 for n in range(1, 1001)]
        self.client.namespaces = other + [copy.deepcopy(NAMESPACE_RECORD)]
        self.assertEqual(self.run_upgrade()["state"], "COMPLETE")
        self.assertEqual(self.client.inventory_calls, 6)
        self.client = FakeClient()
        self.client.namespaces = other[:999] + [copy.deepcopy(NAMESPACE_RECORD),
            dict(NAMESPACE_RECORD, id="f" * 32, **{"class": "ExtraOwnedClass"})]
        with self.assertRaisesRegex(upgrade.UpgradeError, "NAMESPACE_OR_IDENTITY_MISMATCH"):
            self.run_upgrade()
        self.assertEqual(self.client.inventory_calls, 2)
        self.assertFalse(self.client.puts)

    def test_namespace_rechecked_before_and_after_write(self):
        for stage in (2, 3):
            self.client = FakeClient()
            state = self.state / str(stage)
            def change():
                if self.client.inventory_calls == stage:
                    self.client.namespaces[0]["use_sqlite"] = False
            self.client.on_inventory = change
            with self.subTest(stage=stage), self.assertRaisesRegex(upgrade.UpgradeError, "NAMESPACE_OR_IDENTITY_MISMATCH"):
                upgrade.ensure_upgrade(self.client, SOURCE, BROKER, ACCOUNT, state)
            self.assertEqual(len(self.client.puts), 0 if stage == 2 else 1)
            if stage == 3:
                self.assertEqual(upgrade.read_private(state / "receipt.json")["state"], "UPLOAD_REQUESTED")

    def test_incomplete_malformed_duplicate_and_oversized_inventories_refuse_upload(self):
        for change in ("missing_info", "wrong_page", "wrong_count", "missing_row", "duplicate", "too_large"):
            self.client = FakeClient()
            original = self.client.request
            def broken(url, **kwargs):
                value = original(url, **kwargs)
                if "/namespaces?" in url:
                    if change == "missing_info":
                        del value["result_info"]
                    elif change == "wrong_page":
                        value["result_info"]["page"] = 2
                    elif change == "wrong_count":
                        value["result_info"]["count"] = 0
                    elif change == "missing_row":
                        value["result_info"]["total_count"] = 2
                    elif change == "duplicate":
                        value["result"].append(copy.deepcopy(value["result"][0]))
                        value["result_info"].update(count=2, total_count=2)
                    elif change == "too_large":
                        value["result_info"]["total_count"] = 10001
                return value
            self.client.request = broken
            with self.subTest(change=change), self.assertRaisesRegex(upgrade.UpgradeError, "NAMESPACE_INVENTORY_"):
                self.run_upgrade()
            self.assertFalse(self.client.puts)

    def test_selected_saved_profile_must_match_broker_account_and_private_auth(self):
        base = upgrade.private_dir(Path(self.tmp.name) / "runner")
        upgrade.atomic_json(base / "repository.json", {"repository": upgrade.REPOSITORY,
            "repository_id": str(upgrade.REPOSITORY_ID), "worker_name": upgrade.WORKER})
        selected = {"operation_id": OPERATION, "account_id": ACCOUNT, "broker_url": BROKER, "source_sha": OLD_SOURCE}
        upgrade.atomic_json(base / "current-profile.json", selected)
        auth = base / "operations" / OPERATION / "profile/.wrangler/config/default.toml"
        auth.parent.mkdir(parents=True)
        auth.write_text('oauth_token="fixture-only"')
        auth.chmod(0o600)
        self.assertEqual(upgrade.selected_profile(base, BROKER, ACCOUNT), selected)
        with self.assertRaisesRegex(upgrade.UpgradeError, "PROFILE_MISMATCH"):
            upgrade.selected_profile(base, BROKER, "f" * 32)
        auth.chmod(0o644)
        with self.assertRaisesRegex(upgrade.UpgradeError, "SAVED_AUTHORIZATION_REQUIRED"):
            upgrade.selected_profile(base, BROKER, ACCOUNT)

    def test_token_refresh_is_noninteractive_and_never_exposes_token_to_stdout(self):
        base = upgrade.private_dir(Path(self.tmp.name) / "runner")
        upgrade.atomic_json(base / "guest-owner.json", {"owner": "aaris-cf-runner", "guest": "aaris-cf-1476186335"})
        secret = "fixture_private_token_" * 4
        response = subprocess.CompletedProcess([], 0, json.dumps({"token": secret}).encode())
        output = io.StringIO()
        with patch.object(upgrade.subprocess, "run", return_value=response) as run, patch("sys.stdout", output):
            self.assertEqual(upgrade.saved_token(base, {"operation_id": OPERATION}), secret)
        self.assertNotIn(secret, output.getvalue())
        call = run.call_args
        self.assertEqual(call.kwargs["stdin"], subprocess.DEVNULL)
        self.assertEqual(call.kwargs["stderr"], subprocess.DEVNULL)
        self.assertIn("'auth','token','--json'", upgrade.TOKEN_CHILD)
        self.assertNotIn("'auth','login'", upgrade.TOKEN_CHILD)
        self.assertNotIn("'login','--", upgrade.TOKEN_CHILD)
        self.assertIn("WRANGLER_WRITE_LOGS='false'", upgrade.TOKEN_CHILD)

    def test_source_requires_canonical_history_and_git_blob_integrity(self):
        self.sources.stop()
        class SourceClient:
            valid_history = True
            valid_hash = True
            def request(self, url):
                if url.endswith(upgrade.REPOSITORY):
                    return {"id": upgrade.REPOSITORY_ID, "full_name": upgrade.REPOSITORY, "owner": {"id": upgrade.OWNER_ID}}
                if "/compare/" in url:
                    return {"status": "ahead", "merge_base_commit": {"sha": SOURCE if self.valid_history else OLD_SOURCE}}
                content = b"reviewed-module"
                object_hash = hashlib.sha1(b"blob " + str(len(content)).encode() + b"\0" + content).hexdigest()
                return {"type": "file", "encoding": "base64", "content": base64.b64encode(content).decode(),
                        "size": len(content), "sha": object_hash if self.valid_hash else "0" * 40}
        client = SourceClient()
        self.assertEqual(set(upgrade.source_files(client, SOURCE)), set(upgrade.FILES))
        client.valid_history = False
        with self.assertRaisesRegex(upgrade.UpgradeError, "SOURCE_NOT_CANONICAL_MAIN"):
            upgrade.source_files(client, SOURCE)
        client.valid_history, client.valid_hash = True, False
        with self.assertRaisesRegex(upgrade.UpgradeError, "SOURCE_INVALID"):
            upgrade.source_files(client, SOURCE)


if __name__ == "__main__":
    unittest.main()
