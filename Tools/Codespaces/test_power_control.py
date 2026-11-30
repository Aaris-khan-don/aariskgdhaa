#!/usr/bin/env python3
"""Offline lifecycle tests: no credentials, network, real SSH or writes."""
import unittest
from power_control import (
    APIError, BROKER_RE, MINIMAL, REPO, REPO_ID, OWNER_ID, Refusal,
    control, digest, parse_event,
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

    def __call__(self, path, method="GET"):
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


def run(fake, action, **kwargs):
    return control(fake, action, digest(MACHINE), idle_check=kwargs.pop("idle_check", lambda _: True),
                   sleep=lambda _: None, polls=2, **kwargs)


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
            run(fake, "stop", idle_check=lambda _: False)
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
        with self.assertRaisesRegex(Refusal, "OUTCOME_PENDING"):
            run(fake, "start")
        self.assertFalse(fake.writes)


if __name__ == "__main__":
    unittest.main()
