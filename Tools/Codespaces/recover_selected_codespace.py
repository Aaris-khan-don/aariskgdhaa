#!/usr/bin/env python3
"""Recover an uncommitted predecessor when a different Codespace is selected."""
import http.client
import json
import os
from pathlib import Path
import re
import sys
from urllib.parse import urlsplit

INSTALL = Path.home() / ".local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces"


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def broker_receipt(controller, old, action):
    # This is the exact origin used for prepare. HTTPSConnection never follows redirects.
    import switch_controller as sc
    origin = old["broker_url"]
    require(sc.BROKER_RE.fullmatch(origin), "BROKER_ORIGIN_UNCONFIRMED")
    grant = sc.read_json(controller.secrets_file()).get("agent_token", "")
    require(re.fullmatch(r"[0-9a-f]{64}", grant), "SAVED_TRANSACTION_GRANT_MISSING")
    connection = http.client.HTTPSConnection(urlsplit(origin).hostname, timeout=25)
    try:
        connection.request("POST", f"/agent/{old['machine']}/transaction",
                           json.dumps({"operation": action, "transaction_id": old["id"]}),
                           {"Authorization": "Bearer " + grant, "Content-Type": "application/json"})
        response = connection.getresponse()
        require(response.status == 200, f"BROKER_{action.upper()}_HTTP_{response.status}")
        value = json.loads(response.read(32769))
    finally:
        connection.close()
    require(value.get("ok") is True and value.get("transaction_protocol") == 1
            and value.get("transaction_id") == old["id"] and value.get("machine") == old["machine"]
            and value.get("selected") is False and type(value.get("generation")) is int
            and type(value.get("active_generation")) is int
            and value["generation"] == value["active_generation"] + 1,
            "OLD_BROKER_GENERATION_UNCONFIRMED")
    return value


def recover(c, sc):
    require(c.lock.acquire(), "ANOTHER_SETUP_IS_RUNNING")
    c.config = sc.read_json(c.config_file)
    selected = c.read_codespace_selection("codespace_selected")
    require(selected and selected.get("status") == "COMPLETE", "NO_COMPLETED_SELECTION")
    ident = c.config.get("operation", "")
    require(sc.OP_RE.fullmatch(ident), "NO_SAVED_OPERATION")
    old = sc.read_json(c.base / "operations" / ident / "operation.json")
    require(old.get("id") == ident and old.get("command") == "codespace", "CHECK_SAVED_OPERATION")
    c.op = old
    c.validate_operation()
    if old.get("machine") == selected["machine"] or old.get("status") == "CANCELLED":
        return  # The normal controller owns this case.
    require(old.get("phase") == "AGENT_COMMIT_RECONCILE" and old.get("commit_requested") is True
            and old.get("remote_prepared") is True and not old.get("agent_ready")
            and not old.get("committed") and old.get("handover_error") == "JOB_COMPLETION_UNCONFIRMED",
            "PREDECESSOR_REQUIRES_INDIVIDUAL_REVIEW")
    profile = selected["hosting_profile"]
    user = c.github_user(profile)
    require(user.get("id") == selected["hosting_user_id"] == old.get("hosting_user_id")
            and user.get("login", "").lower() == selected["hosting_login"].lower()
            and user.get("login", "").lower() == old.get("hosting_login", "").lower(),
            "HOSTING_ACCOUNT_UNCONFIRMED")
    # Inspect the complete owner inventory, never treating a failed lookup as deletion.
    inventory = c.gh_json(["api", "--paginate", "--slurp", "user/codespaces?per_page=100"], profile)
    require(isinstance(inventory, list) and inventory, "HOSTING_INVENTORY_INCOMPLETE")
    machines = [m for page in inventory for m in page["codespaces"]]
    names = {m["name"] for m in machines}
    require(all(page.get("total_count") == len(names) for page in inventory)
            and len(machines) == len(names) and selected["machine"] in names,
            "HOSTING_INVENTORY_INCOMPLETE")
    old_present = old["machine"] in names
    if not old_present:
        rc, raw = c.gh(["api", "--include", "user/codespaces/" + old["machine"]], profile, check=False)
        require(rc and re.match(r"HTTP/\S+ 404\b", raw), "OLD_MACHINE_ABSENCE_UNCONFIRMED")
    print("पुराना handover:", old["machine"], "\nचुना हुआ Codespace:", selected["machine"], flush=True)
    receipt = broker_receipt(c, old, "status")
    if receipt["state"] in ("draining", "prepared"):
        receipt = broker_receipt(c, old, "abort")
    require(receipt["state"] == "aborted", "OLD_HANDOVER_ABORT_UNCONFIRMED")
    if old_present:
        proof = c.remote_transaction("inspect-abort")
        require(proof.get("transaction_id") == ident and proof.get("state") == "ABORTED"
                and proof.get("abort_verified") is True, "OLD_MACHINE_JOURNAL_UNCONFIRMED")
    old.update(status="CANCELLED", handover_state="ABORTED")
    c.cleanup_secret()
    c.save()
    print("पुराना handover बंद होने की पुष्टि मिली। अब चुने हुए Codespace पर resume होगा।")


if __name__ == "__main__":
    os.umask(0o077)
    require((INSTALL / "switch_controller.py").is_file(), "TERMUX_CONTROLLER_MISSING")
    sys.path.insert(0, str(INSTALL))
    import switch_controller as sc
    controller = sc.Controller()
    try:
        recover(controller, sc)
    except sc.SetupError as exc:
        raise SystemExit(exc.code) from None
    except (OSError, ValueError, KeyError, TypeError, http.client.HTTPException) as exc:
        raise SystemExit("RECOVERY_UNCONFIRMED_" + type(exc).__name__.upper()) from None
    finally:
        controller.close()
