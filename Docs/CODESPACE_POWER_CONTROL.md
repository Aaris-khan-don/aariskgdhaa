# Codespace power and saved-agent recovery (owner-only)

The lifecycle control plane is GitHub Actions, not the Codespace itself.
It uses the existing encrypted repository secret `CODESPACE_PAT` and repository
variable `AARIS_BROKER_URL` published by the Termux controller at SAVE_CONNECTION
after verified `CD --resume` handover. Do not add another credential vault or
copy a hosting token into Cloudflare, an issue, a command, or a Git commit.

## Account changes

- Run CF when switching the Cloudflare account, then CD to select the hosting
  GitHub account and its exact Codespace, and CD --resume to complete handover
  and SAVE_CONNECTION. If only CF or plain CD completed, the previous committed
  connection remains selected. Do not start or stop a candidate prematurely.
- MAIN changes the Unity source repository, not the hosting Codespace.
- The owner-authorized ChatGPT Cloudflare connection must correspond to the
  selected Cloudflare account. Reconnect the plugin if the account changes and
  the connector still sees the former account.
- On every request rediscover the current broker and active machine. Never
  reuse a historic machine name or previous hash.

## Agent / ChatGPT procedure

1. Use the connected GitHub tool to confirm authenticated login and numeric
   owner ID 362433507 for repository ID 1476186335.
2. Through the connected Cloudflare management tool, get the current account
   Workers subdomain (GET /accounts/{account_id}/workers/subdomain) and the
   settings of script aaris-turbo-unity-game-aris. Resolve the MACHINES Durable
   Object namespace. Query the registry:
   `SELECT json_extract(value,'$.machine') AS active_machine FROM config WHERE key='active_target'`.
   Require exactly one valid active target. For start/status a stale heartbeat
   is expected when the exact machine is stopped; do not pick another machine.
3. Construct the actual verified Worker origin
   `https://aaris-turbo-unity-game-aris.<subdomain>.workers.dev`. Compute lowercase
   SHA-256 hex of the UTF-8 origin and of the exact case-sensitive machine name.
   The GitHub issue must contain only these opaque selectors. No private names,
   tokens, URLs, Unity details, logs or terminal output are needed.
4. Create **one** issue in the canonical repository with the exact title
   `AARIS POWER STATUS`, `AARIS POWER START` or `AARIS POWER STOP`. For saved-agent
   recovery use `AARIS POWER RESUME` only after the additional checks below. Its whole
   body is `v1 <broker_sha256> <machine_sha256>` (no Markdown backticks).
   This is an owner-only trigger. The workflow verifies the repository, owner,
   current published broker, hosting token identity and exact Codespace ID.
   No name guessing, creating, deleting, rebuilding or other machines.
5. Read the workflow's result comment on that issue. It reports fixed
   `AARIS_POWER_*` and provider state only; the issue is closed after reporting.
   A created issue or green workflow badge is not proof of a state change.
   `AARIS_POWER_CONFIRMED state=Available` or `state=Shutdown/Stopped` proves
   the provider state only. Already-in-state is a successful idempotent no-op.
   On pending/unknown outcome check STATUS; never blindly repeat a mutation.
6. After a successful start, verify the same Cloudflare machine heartbeat and
   a bounded pwd command per AGENTS.md. The minimal devcontainer postStart
   hook reuses the committed agent generation. If that process did not return,
   use the limited saved-agent recovery below. Expired/revoked agent credentials
   or missing startup files may still require the existing signed bootstrap
   (CD --resume); never claim terminal access from GitHub Available alone.

## Resume an already approved saved agent

`AARIS POWER RESUME` is a fixed maintenance action for the selected, already
`Available` minimal Codespace. It uses the same owner/repository/main checks,
private hosting credential and `v1 <broker_sha256> <machine_sha256>` issue body.
It never starts a stopped Codespace, changes accounts, creates a grant, installs
software or dispatches another bootstrap. A disconnected terminal is not evidence
that the saved hosting token needs replacement.

Immediately before submitting RESUME, rediscover the active target through
Cloudflare. Require its committed transaction to be `ready` with the selected
generation, `dispatch_pause` empty and `handoff_pause` absent or empty. Inspect
queued/running work; preserve and reconcile any uncertain prior operation.
The scoped agent control-status API does not expose `handoff_pause`, so this
Cloudflare preflight and the final real command check remain necessary.

The workflow rechecks the exact provider identity, `Available` state and minimal
devcontainer before one bounded SSH operation. The fixed remote helper:

- Verifies the existing startup hook, installed transaction helper and saved
  agent source against SHA-256 digests from the reviewed workflow checkout.
  It refuses changed/missing code instead of overwriting the project.
- Requires the matching local `READY` generation, broker and machine, an
  unexpired owner-private session, and no unfinished or uncertain journal.
- Retains the existing installation and transaction request locks through
  checks and launch. A rollback request cannot race the readiness check. A
  held singleton lock also prevents starting a competing unrecorded agent.
- Uses only authenticated `control/status` and `transaction/status` operations
  to verify no running/expired jobs, no dispatch pause, and exact selected
  backend transaction/generation/expiry. It sends no commit, drain, resume,
  rollback, probe, next or credential-rotation operation.
- Calls the byte-verified existing `launch_agent` while holding those locks.
  It deliberately does not call the whole `--ensure` path, which can resume a
  pending handover. No generation pointer, journal or pause flag is rewritten;
  only the approved process's normal PID/log/status files may change.

The broker's existing status endpoint retains its own idempotent reconciliation
behavior; this maintenance action does not change that protocol or its trust
rules. Its local checks and locks prevent it from requesting a new handover.

`AARIS_POWER_AGENT_PROCESS_STARTED state=Available` means the saved process was
launched. `AARIS_POWER_AGENT_ALREADY_RUNNING state=Available` means the existing
owned process was found. Neither proves broker connectivity or terminal access.
Verify a fresh heartbeat and a completed bounded `pwd`, exit code `0`, returning
the expected project directory before reporting the connection restored.

Refusals are fixed classifications only: missing/expired/rejected session,
unsafe or changed source, context mismatch, busy, reconciliation required, or
unconfirmed backend. Even a zero SSH exit with a missing/unknown marker is a
failure. `AARIS_POWER_AGENT_RESUME_OUTCOME_PENDING` means the call may have ended
after launch; reconcile heartbeat/process evidence instead of blindly replaying
it. Keep raw SSH output, runtime files, tokens and endpoint values private.
An expired saved agent session uses the existing signed recovery path; RESUME
does not extend its lifetime or weaken its checks.

## Stop safety and limitations

Only stop on explicit owner authorization after work is saved. Inspect the
selected machine's authenticated command queue for queued/running non-watch
jobs. Do not stop while Unity Editor, project provisioning, LFS, builds or
agent jobs are active. The workflow also checks the exact available machine
over bounded SSH for known busy processes and agent children and fails closed
if the idle probe cannot be confirmed. This supplemental probe cannot prove
all application state is saved; the caller must check that separately.
Stopping does not delete the Codespace or modify source, but /tmp, processes
and unsaved memory may be lost. Starting an unreviewed legacy devcontainer
requires manual review; only the known minimal config is automatically started.
GitHub quota/billing, credential revocation, permissions and transitions may
prevent a start. There is no always-on restart loop or idle-timeout override.

The workflow exists on main only after review/merge. Offline unit tests do
not prove a live start/stop. First run read-only STATUS; only perform an
explicitly authorized stop/start round trip after ensuring all work is saved.
