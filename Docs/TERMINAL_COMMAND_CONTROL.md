# Private terminal commands and persistent file writing

This is the owner-side control layer for the existing Aaris Cloudflare terminal.
It uses the same selected Worker, private Durable Object SQL queue and installed
Codespace agent. It does not add a public shell, a new credential store or an
inbound Codespace port.

Canonical repository: `sundamunda299-rok/Unity-Game-Aris`.
Use the current selected connection from the registry, never a machine or
account copied from a historical example. The current Worker name is
`aaris-turbo-unity-game-aris`; resolve its `MACHINES` binding through the
authenticated Cloudflare management connector.

## What the live audit actually showed

At the beginning of the 2026-11-30 audit, the selected private queue contained
14 ordinary jobs: 13 completed with exit 0 and one failed validation. No job
remained queued or running. Their recorded queue delays were 0–2 seconds;
the longest execution lasted 191 seconds. These are observations of those
jobs, not a latency guarantee.

The failed job contained one 4,799-character argument. The installed agent
allows at most 4,096 characters per argument, so it rejected that command
with the generic `INVALID_ValueError` after the queue had claimed it. That
was an input-size error, not evidence that the terminal was disconnected.
The earlier Git LFS hook conflict and Codespaces shutdown/start conflicts
were separate setup and provider-lifecycle problems.

## Small commands: validate before enqueueing

`Tools/Turbo/terminal_client.py` prepares and interprets private query/v2 plans.
It has no network credentials and does not submit a command by itself. The
connected Cloudflare tool sends the resulting request body to the selected
account and namespace.

The planner retains the installed protocol's limits: at most 64 arguments,
4,096 characters per argument, 16,384 argument characters in total, a real
working directory under `/workspaces`, and a runtime between 1 and 3,600
seconds. It also checks NULs, lexical traversal, exact integer types and a
conservative serialized UTF-8 byte budget. The remote agent remains the
authority for filesystem resolution and its own execution checks.

A moderately sized Python source can be split into checked arguments within
the existing total budget. Larger scripts use the file-transfer workflow
below; increasing an argv limit is not a substitute for a file transport.

Before sending the enqueue plan:

1. Rediscover the Worker binding and the registry's exact active machine.
2. Read the machine's current generation, ready transaction and heartbeat.
3. Preserve the prepared job document, ID and expiry for reconciliation.
4. Send the bound-parameter query/v2 body to that exact machine's object.

The enqueue SQL rechecks machine-local readiness, generation, heartbeat,
pause flags and queue capacity. It never replaces an existing job. An
existing ID must match the original specification exactly. Registry and
machine state live in different Durable Objects; the owner-side discovery
and the Worker's dispatch fencing both remain necessary.

## Read status and output without guessing

Use bounded output pages with an increasing sequence cursor. Keep the cursor
and accumulated execution evidence when a response is interrupted. A terminal
status and complete output consumption are separate facts: a successful job
may still have unread output pages.

| Observation | Meaning |
| --- | --- |
| Queued with a fresh agent | Waiting for dispatch or capacity. |
| Queued with stale heartbeat or a pause | Connection/readiness needs diagnosis. |
| Running without execution evidence | Claimed by the Worker; process start is not yet proved. |
| Child-start/liveness marker | The optional wrapper observed a child process; this is not percentage progress. |
| Completed, exit 0, complete output | Successful command result, subject to its expected output. |
| Expired while still queued | The dispatch window ended before execution was claimed. |
| Overdue running or `agent_lease_expired` | Outcome needs reconciliation; do not automatically execute the work again. |

Dispatch expiry applies to queued work. A running command can legitimately
continue beyond that timestamp within its own runtime budget. A missing HTTP
response is not proof that an enqueue, claim or command failed.

The optional progress wrapper preserves child stdout/stderr and reports
observed start, periodic liveness and exit. It does not invent completion
percentages or suppress errors. Commands still share the existing bounded
process group and timeout behavior.

## Large scripts and patches: transfer, verify, then act

`Tools/Turbo/terminal_transfer.py` transfers a bounded file in small chunks
through ordinary validated commands. A transfer can contain up to 8 MiB;
large game assets should continue to use Git LFS or the project's asset
pipeline. The existing command argument limits remain in force.

The helper stages files under an owner-private `.git/aaris-terminal` directory
inside the selected project. Its public runtime is installed in a separate
versioned location from pinned, checksum-verified repository content. It does
not replace the installed agent, its generation, credentials, startup files
or setup receipts.

1. Prepare immutable transfer metadata and per-chunk hashes locally.
2. Initialize the private transfer and inspect its status.
3. Submit only missing chunks, respecting the command queue's capacity.
4. After every chunk is acknowledged, finalize the complete file.
5. Require matching total size and whole-file SHA-256.
6. Send a separate reviewed execution or editing command.

An identical chunk replay is idempotent. A conflicting chunk, changed
metadata, missing part, invalid path or unsafe file is refused. Finalization
does not execute Python, run a shell or apply a patch. A separate execution
step verifies integrity again before using the artifact.

## Keep one writer open and append more text

When the complete file is not known yet, use the persistent writer instead
of preparing a fixed transfer. This implements the owner's requested
"start once, then keep adding text underneath" workflow. OPEN creates one
private draft; subsequent APPEND commands address the same writer ID.
It is an assistant-side mode, not a new public browser button or shell.

| Action | Helper API | Result |
| --- | --- | --- |
| OPEN | `writer_plan`, `writer_begin_argv` | Creates or reconciles one private draft. |
| APPEND | `writer_append_job` | Prepares the next piece and saves its exact sequence/job identity. |
| Check/resume | `writer_status_argv`, `writer_acknowledge` | Reconciles bytes, checksum and the pending piece. |
| SAVE | `writer_save_argv` | Seals and assembles only the expected complete file. |
| RUN | `writer_execute_argv` | Separately verifies and executes finalized Python bytes. |

Each draft allows up to 8 MiB and 4,096 pieces, with 1–8,192 bytes per
append. Transport splits the base64 into arguments of at most 3,072
characters. UTF-8 can cross a piece boundary because the helper assembles
bytes before Python reads the source. Newlines are preserved exactly;
append does not invent or remove a line break.

Persist the local writer plan before OPEN. After the empty OPEN result,
create its receipt with `writer_session(plan, opened_status)`. Keep the
complete intended bytes locally for SAVE's final size/hash check. For every
piece, the owner's orchestration is:

```python
# Import terminal_client and terminal_transfer from the reviewed Tools/Turbo.
# helper_path comes from the verified pinned runtime-install receipt.
# project, machine and generation come from fresh selected-target discovery.
pending = terminal_transfer.writer_append_job(
    session, helper_path, project, piece_bytes
)
# Atomically save `pending` in owner-private storage BEFORE submitting it.
job = pending["pending"]["job"]
request_body = terminal_client.enqueue_plan(job, machine, generation)
# Send through the authenticated Cloudflare management connector; then read
# bounded status/output pages with terminal_client and retain its cursor.
# Parse the successful append receipt from stdout, or reconcile writer-status.
session = terminal_transfer.writer_acknowledge(pending, append_receipt)
# Atomically save the acknowledged receipt before preparing the next piece.
```

If submission or its reply is interrupted, keep `pending`: calling
`writer_append_job` with that same receipt and the same bytes returns the
original job and expiry. A different piece is refused until reconciliation.
Do not fetch `next_sequence` and blindly resend old text as a new append.
An exact remote sequence/hash replay leaves the draft unchanged. Conflicts,
sequence gaps and appending after SAVE are refused.

SAVE requires the full local mirror's exact byte count and SHA-256. A wrong
hash leaves the draft open. Interrupted finalization resumes the same seal
and artifact; it never truncates the draft or silently starts another.
The artifact is owner-private (`0600`, within `0700` directories). SAVE
does not run code. For Python, the separate RUN operation hashes the bytes
again and compiles those same verified bytes. A patch or data draft remains
data until an appropriate separate action is reviewed and performed.

To install the public helper, prepare `bootstrap_argv(project, commit, sha256)`
using the reviewed exact repository commit and the SHA-256 of
`Tools/Turbo/terminal_transfer.py`. Run that small argv through the normal
validated client. The bootstrap uses a bounded HTTPS fetch from the canonical
repository, refuses redirects, verifies the bytes and installs a separate
versioned helper. Keep its returned `helper_path`; do not guess an old path
or replace the installed agent to make the writer available.

For source edits, first read the current target file/revision, prepare the
patch against that version, and run the appropriate dry-run/check. Verify
the expected target still matches before applying. Uploading a valid patch
does not authorize overwriting another person's or process's newer work.

## Verified live acceptance

On 2026-11-30 at 23:28 IST, the current selected Codespace passed the complete
writer workflow through the existing Cloudflare command queue. The reviewed
public helper at commit `10860b9addb76535a8bfb82eb8c974c9ad2cb416` was
installed separately with SHA-256
`b38c162d5245c71956cb11ffd56ece27baa493ed4441c8f36f56fe2e6954fdad`.

| Live check | Observed result |
| --- | --- |
| Validated small command | Completed, exit 0, observed STARTED/EXIT and complete output. |
| OPEN | Empty private writer returned OPEN. |
| Three APPEND pieces | 8,192 + 8,192 + 8,192 = 24,576 exact bytes. |
| Duplicate first piece | `replayed=true`; size remained 8,192 bytes and sequence remained 1. |
| Resume after second piece | Remote status proved sequence 2 / 16,384 bytes; the saved pending receipt reconciled without another append. |
| SAVE | READY with the local mirror's exact size and whole SHA-256. |
| Separate RUN | `AARIS_LARGE_WRITER_PASS`, exit 0, complete output. |
| Preservation | Artifact mode `0600`, original project checkout clean, persistent Editor executable present. |

The test file included Hindi/Urdu text and retained its exact bytes. The
23 client and 20 transfer/writer tests also passed, with independent reviewer
reruns and a separate filesystem reopen/CRLF/split-UTF-8 fixture. See
[PR #39](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/39).
This establishes terminal and file-writing behavior on the selected machine;
it is not a Unity scene import, C#/shader compilation or handset FPS result.

## Recovery boundaries

These helpers add validation, resumable file transport and clearer evidence
without changing the installed agent/Worker protocol. They do not claim
exactly-once execution of arbitrary commands. In particular, the current
protocol can lose a claim response or a completion report; a client must
reconcile the existing job and its side effects rather than invent a new ID.

Idle agent polling and the live viewer have separate Cloudflare costs. The
current agent's one-second idle polling is not changed by this helper.
Changing it, introducing claim acknowledgements or persisting the agent's
completion outbox requires a separately reviewed transactional runtime update.
Keep existing source hashes and OIDC owner/workflow checks intact. A normal
power RESUME reconnects an approved generation; it is not a code installer.

Cloudflare's [Durable Objects pricing](https://developers.cloudflare.com/durable-objects/platform/pricing/)
documents distinct request and SQL-storage budgets. Do not label source-based
request-rate estimates as measured account usage or promise that one polling
change prevents every quota failure.

Keep private job specifications, output, transfer files and credentials out
of public issues, commits, release artifacts and screenshots. The repository
stores reusable public code and non-secret acceptance summaries only.
