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
   `AARIS POWER STATUS`, `AARIS POWER START`, `AARIS POWER STOP` or
   `AARIS POWER RESTART`. Use RESTART when the owner authorizes STOP followed
   by START. For saved-agent
   recovery use `AARIS POWER RESUME` only after the additional checks below. Its whole
   body is `v1 <broker_sha256> <machine_sha256>` (no Markdown backticks).
   This is an owner-only trigger. The workflow verifies the repository, owner,
   current published broker, hosting token identity and exact Codespace ID.
   No name guessing, creating, deleting, rebuilding or other machines.
5. Read the workflow's result comment on that issue. It reports fixed
   `AARIS_POWER_*` classifications for the provider and saved-agent process
   separately, their observed states and the final phase. The issue is closed after reporting.
   A created issue or green workflow badge is not proof of a state change.
   `AARIS_POWER_CONFIRMED state=Available` or `state=Shutdown/Stopped` proves
   the provider state only. Already-in-state is a successful idempotent no-op.
   `AARIS_POWER_STOP_ACKNOWLEDGED state=ShuttingDown` acknowledges shutdown in
   progress; it does not mean `Shutdown`. On pending/unknown outcome reconcile
   the completed request; never blindly repeat a mutation or submit competing
   control issues while its run is active.
6. START and RESTART automatically attempt the same guarded saved-agent recovery
   after provider availability is confirmed. Verify the same Cloudflare machine heartbeat and
   a bounded pwd command per AGENTS.md. The minimal devcontainer postStart
   hook reuses the committed agent generation. If that process did not return,
   use the limited saved-agent recovery below. Expired/revoked agent credentials
   or missing startup files may still require the existing signed bootstrap
   (CD --resume); never claim terminal access from GitHub Available alone.

## One bounded restart request

An owner-authorized `AARIS POWER RESTART` uses one issue and one run. Resolve the
target only once: its numeric machine, hosting-owner and repository identities
remain pinned through the STOP, START and agent-recovery phases. The original
saved-work and private queue/idle preflight still applies before STOP.

For an initially `Available` target, the workflow sends at most one STOP after
the idle check. It does not wait for repeated full shutdown polling windows.
When GitHub reports the literal `ShuttingDown` state, it records
`STOP_ACKNOWLEDGED` and promptly attempts START against that same verified
machine. This START-during-transition permission is limited to the explicit
RESTART intent; `ShuttingDown` is never treated as an alias for `Shutdown`.
Standalone STOP also returns the acknowledgement promptly once observed.

A definite START HTTP `409` permits a delayed retry after another identity,
state and minimal-devcontainer check. There are at most **six total START
attempts**, including the first.
After a definite `409` to a START made while `ShuttingDown`, the controller
waits for an observed `Shutdown`/`Stopped` before sending another START. It
keeps checking pinned identity/configuration and the existing deadline during
this wait. An observed `Starting` moves it to read-only reconciliation, even
if a later read reports a stopped state. This avoids consuming all attempts
while shutdown is still underway without delaying the initial START attempt.

A successful or uncertain START response,
including a transport timeout, `408`, `429` or server failure, permits reads
only afterward. An observed `Starting` transition also permits reads only.
Unknown STOP responses are reconciled with reads and never cause a second STOP.
Hard quota, authorization and missing-target failures return immediately.

An old `Available` response after STOP cannot complete RESTART or trigger agent
recovery. The workflow must observe the stop transition, then an accepted or
uncertain START or an actual starting transition before accepting availability.
If RESTART begins with a stopped machine, it performs start-only and reports
`STARTED_FROM_STOPPED`. If a transition is already underway, it reports
`STARTED_FROM_TRANSITION`; neither claims a new stop/start round trip.

The lifecycle has one **180-second monotonic deadline**, including discovery,
API reads/writes, the idle probe and sleeps. Each HTTP operation is limited to
10 seconds or the remaining budget, whichever is smaller, with a wall-clock
guard for blocking operations. Agent recovery has a separate maximum
75-second budget. The workflow reserves time for publishing the two results;
it does not run an unbounded status loop or create a STATUS issue per poll.
Action queue time and GitHub's own transition duration are outside our control.

GitHub workflow reruns (`GITHUB_RUN_ATTEMPT > 1`) cannot replay START, STOP,
RESTART or RESUME. They return `MUTATION_REPLAY_REFUSED` before resolving or
operating on a machine. STATUS may still read. After an unknown outcome, use
fresh evidence to decide the next authorized request rather than rerunning the
old mutation event.

Provider availability remains visible even if saved-agent recovery fails or
times out. A process marker alone never means the terminal is restored: require
the fresh heartbeat and completed bounded `pwd` described above. Offline tests
cover the ordering and safety contract; a real same-machine power cycle and
completed command are separate acceptance evidence.

## Latest live acceptance on the selected connection — 2026-11-30

After setup recovery, the owner requested another real same-machine cycle.
[RESTART #36](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/36#issuecomment-7286257345)
acknowledged shutdown and attempted START about 0.28 seconds later. Its repeated
transition conflicts ended in an uncertain START and a bounded final
`OUTCOME_PENDING state=Shutdown`. After that run completed and fresh private
identity/readiness/idle checks passed,
[START #37](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/37#issuecomment-7286287406)
confirmed `Available` about 10.6 seconds after requesting START from `Shutdown`,
then confirmed `AGENT_ALREADY_RUNNING`.

A fresh private command completed with exit 0 at 22:56:52 IST. Its `pwd` was
the expected project directory and its boot ID differed from the pre-stop
snapshot. The setup remained `COMPLETE`/`ready_to_open`, the persistent Editor
executable and mode remained intact, the project revision and clean checkout
were unchanged, and all 17 existing hook contents/modes matched. No source
download, installation, credential replacement or second STOP was needed.
This establishes the actual power cycle and terminal recovery on the current
connection; the earlier quota failure below belongs to a different account.

The transition-conflict fix above is covered by focused regression tests.
The successful live cycle used the previous controller with its reconciled
follow-up START; it is not a live acceptance run of the later fix. Unity scene
import, compilation, a fresh license activation and handset FPS were not
tested by this power cycle. Temporary Unity import caches may need rebuilding
even when the persistent Editor and source survive.

## Earlier live acceptance evidence — 2026-11-30

The deployed controller at main `20947e170ee5e2ffa7b6cd7d67af71b6b48cb176`
passed 43 lifecycle/recovery tests and 15 saved-session diagnostic/permission
tests before the live test. Three relevant pull-request workflows passed.

| Check | Observed result |
| --- | --- |
| Immediate transition attempt | [RESTART #31](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/31#issuecomment-7284089671) acknowledged `ShuttingDown` and issued START approximately 0.18 seconds later. |
| Bounded uncertainty | Five definite conflicts, then one uncertain START response; reads only afterward, ending within the lifecycle deadline with `Shutdown`. That run was not a complete successful restart. |
| Actual subsequent startup | [START #32](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/32#issuecomment-7284163135) started from freshly observed `Shutdown` and confirmed `Available` about 18 seconds after its START request. |
| Saved agent | `AGENT_BACKEND_UNCONFIRMED`; no completed terminal-command proof. |
| Concrete backend failure | During the same startup/recovery window, Cloudflare runtime events at 16:07:39, 16:07:44 and 16:07:50 UTC reported HTTP 500 and `Exceeded allowed volume of requests in Durable Objects free tier.` These events are not evidence of three helper attempts. |

This establishes a real same-machine stop/start cycle and prompt advancement
after the shutdown acknowledgement. Provider availability and terminal
connectivity remain separate results. This backend refusal occurred before
the helper's deferred startup-file mode correction and saved-agent launch.

Cloudflare documents a Free-plan allowance of 100,000 Durable Object requests
per day and a daily reset at 00:00 UTC (05:30 India time). See the
[official limits and pricing](https://developers.cloudflare.com/durable-objects/platform/pricing/).
Repeated power cycles, credential rotation and bootstrap requests do not fix
an exhausted provider request allowance. Keep the selected connection intact
and use the usual guarded recovery only after service is available again.

Audit idle polling as part of long-term recovery: the current agent sleeps one
second between main-loop iterations, and a `next` request makes separate
registry and machine Durable Object calls. The heartbeat also has its own
fanout. HTTP request count, Durable Object invocations and SQL row usage are
different budgets. The runtime quota error proves exhaustion; the exact share
caused by any single caller still requires usage evidence. A pacing change
must be reviewed and installed through the supported agent lifecycle, because
saved-session recovery deliberately verifies the installed source hash.

## Resume an already approved saved agent

`AARIS POWER RESUME` is a fixed maintenance action for the selected, already
`Available` minimal Codespace. It uses the same owner/repository/main checks,
private hosting credential and `v1 <broker_sha256> <machine_sha256>` issue body.
It never starts a stopped Codespace, changes accounts, creates a grant, installs
software or dispatches another bootstrap. A disconnected terminal is not evidence
that the saved hosting token needs replacement.

Immediately before submitting RESUME, START or RESTART, rediscover the active target through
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
  the approved process's normal PID/log/status files may change.
- After every readiness, source, private-session and lock check passes, it may
  remove only the world-write bit (`0o002`) from the exact reviewed public
  `Tools/Turbo/ensure_agent.sh`. This corrects the observed startup-source
  permission failure without overwriting its bytes or changing other mode bits.
  A retained file descriptor, exact hash, owner, type, size, inode and parent
  identity checks constrain the correction to that one file. Hardlinked repair
  targets and changed paths are refused. Private credential and installed-code
  permission checks remain owner-only; no private-file mode is repaired.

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
after the public permission correction or process launch; reconcile the existing
request and heartbeat/process evidence instead of blindly replaying
it. Keep raw SSH output, runtime files, tokens and endpoint values private.
An expired saved agent session uses the existing signed recovery path; RESUME
does not extend its lifetime or weaken its checks.

## Stop safety and limitations

Only stop on the owner's authorization, including the standing project-work
authorization recorded in AGENTS.md, after work is saved. Inspect the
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
not prove a live start/stop. Use STATUS for a separate state-only request when
no power run is active. For an authorized stop/start round trip, preserve work,
check the private queue, and submit one RESTART intent directly.
