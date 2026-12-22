# Termux CF, MAIN and CD

The default project repository is **sundamunda299-rok/Unity-Game-Aris**, branch
**main**. Its GitHub repository ID is **1476186335** and the owner's ID is
**362433507**. The Termux installer and signed bootstrap verify these
identities for the reviewed runtime.

The setup block below installs the commands and starts or resumes `CF`. In the
Cloudflare approval, use the account for the Worker. Run `CD` when adding or
switching the Codespace hosting account. `CD` opens GitHub approval and
saves the confirmed Codespace. Use `CD --resume` later to install the agent
directly from GitHub, verify its Cloudflare terminal and continue project setup
on that machine. It uses saved authorization without opening another GitHub or
Cloudflare sign-in. Use `MAIN OWNER/REPO [BRANCH]` when you want to change the
project selection.

For an already saved hosting selection, `CD --terminal` connects only the
Cloudflare terminal using the saved authorization. It never opens a GitHub
sign-in flow. See [Terminal only](#terminal-only-with-the-saved-account) below
before using an older installed release.

The current runtime uses Worker **aaris-turbo-unity-game-aris**. The phone
stores its state and releases under repository ID **1476186335** and
shares the retained-inode switch lock with earlier installations. Review
[AGENTS.md](../AGENTS.md) for preservation and recovery instructions.

## Install or update and start CF

Paste this block once in Bash in **Android Termux**. If you are in the Linux
guest at a `root@localhost` prompt, run `exit` first.

```bash
(
  command -v curl >/dev/null || pkg install -y curl coreutils || exit
  aaris_installer="$(mktemp "${TMPDIR:-$PREFIX/tmp}/aaris-install.XXXXXXXX")" || exit
  trap 'rm -f -- "$aaris_installer"' EXIT
  aaris_http=(-fsS --http1.1 --proto '=https' --connect-timeout 10 --max-time 35 --retry 1 --retry-all-errors)
  {
    curl "${aaris_http[@]}" \
      https://raw.githubusercontent.com/sundamunda299-rok/Unity-Game-Aris/main/Tools/Codespaces/install_termux_commands.sh \
      -o "$aaris_installer" ||
    { : > "$aaris_installer"; curl "${aaris_http[@]}" -H 'Accept: application/vnd.github.raw+json' \
      'https://api.github.com/repos/sundamunda299-rok/Unity-Game-Aris/contents/Tools/Codespaces/install_termux_commands.sh?ref=main' \
      -o "$aaris_installer"; }
  } &&
    test -s "$aaris_installer" &&
    bash -n "$aaris_installer" &&
    bash "$aaris_installer"
) && source "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh" &&
  bash "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_controller.sh" cf
```

The installer downloads scripts from one canonical commit over HTTPS. It
retries connection resets, switches to the GitHub Contents API if needed,
and saves complete, syntax-checked downloads for the next attempt. It switches
`current` after the release is complete and reuses releases whose saved
checksums match. It adds the interactive functions to `.bashrc` once and
keeps a private backup before editing it. The paste block loads the functions
directly, so it also works with a symlinked `.bashrc`.

A pinned local recovery package can install the same scripts from its bundled
files. It verifies the repository identity, revision and file checksums before
selecting the release. Cloudflare authorization and deployment use the phone's
network after installation.

Termux dependencies include Python, GitHub CLI, curl, jq, coreutils,
util-linux and proot-distro. The first `CCF` also prepares a reusable PRoot
Linux guest for Cloudflare tooling. This initial Linux/package download can
take time and phone storage. Later invocations reuse the guest packages, Node
and the pinned Wrangler executable. After a completed switch, another `CF`
starts a fresh Cloudflare approval. Sign in to the account you want to use.
On Android, the registered loopback address forwards the current OAuth reply
to Wrangler and closes that request after the response. The console shows
when the browser reply reaches Termux. It waits up to 90 seconds for that
reply and up to 22 seconds for the token exchange after the reply arrives.
If the callback listener cannot start, CF tries the official device flow. A
missing browser reply also enables the device flow on the next `CF` attempt.
When Android cannot open the browser, open the fresh Termux link in Chrome on
the same phone.

CF reads the list of accounts authorized by the new approval directly from
Cloudflare before staging the Worker. It reuses verified files and preflight
for the same source revision. The shareable error box reports browser reply,
token exchange, account verification and deployment failures by stage. URLs,
codes and raw Wrangler logs stay private.
Worker source downloads can also fall back to the GitHub Contents API.

## Everyday commands

| Command | Behavior |
| --- | --- |
| `CCF` | Start a Cloudflare account switch, or resume its unfinished operation. |
| `CF` or `cf` | Exactly the same controller as `CCF`. |
| `CF --resume` | Resume only a saved unfinished Cloudflare switch; refuse to start a new switch after completion. |
| `MAIN [OWNER/REPO] [BRANCH]` | Verify or change the saved project GitHub repository and branch. |
| `MAIN --status` | Show the saved project selection locally. |
| `GA` | Sign in to Google in the selected Codespace and choose a Gemini model for read-only [bug review](#gemini-bug-audit). |
| `CD` | Open GitHub approval, then reuse or create a Codespace and save the hosting selection. Repeat to finish an unfinished selection. |
| `CD --resume` | Start the saved, reviewed Codespace when stopped; install its GitHub-hosted agent, verify the Cloudflare terminal, then continue project setup using saved authorization. |
| `CD --terminal` | Connect the saved Codespace's Cloudflare terminal using existing authorization, then stop before project provisioning. |
| `CD --terminal --detach-stale` | Explicitly permit a validated stale predecessor to be detached while preserving unknown job outcomes. |
| `CD --status` | Show the saved hosting selection and any project setup status. |
| `cd` | In interactive Bash, run the same Codespace operation as `CD`. |
| `cd --status` / `cd --resume` / `cd --terminal` | Interactive lowercase equivalents of the corresponding `CD` options. |
| `cd path`, `cd ..`, `cd ~`, `cd -` | Normal Bash directory navigation. |

The `cd` function is installed only in interactive Bash and is not exported.
Noninteractive scripts keep the shell builtin. Use `cd ~` or `builtin cd`
when you want Bash's original no-argument home navigation.

After a completed `CD`, another plain `CD` opens a fresh hosting-account
approval. A paused selection keeps its verified account and any submitted
create request. `CD --resume` requires that saved authorization and never opens
a new account sign-in. It connects the agent before Unity/LFS setup.
The phone retains a started handover's original machine and source revision
until its outcome can be reconciled. Detached Unity/LFS setup can keep
running while `CF` saves a new broker or `CD` selects a hosting account.

## Gemini bug audit

On a phone with the CD release updater, run this once at the Android Termux
Bash prompt. Load only the shortcut file. Replaying the entire shell startup
file can launch another tmux session or Linux guest before GA runs.

```bash
CD --terminal && . ~/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh && GA
```

If CD already verified the terminal and you see a tmux status bar, use the
default detach keys **Ctrl+B**, then **D**. Return to the Termux prompt.
If Google sign-in has started, continue there. Otherwise run just this line
to activate the installed shortcut without repeating the handover.

```bash
. ~/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh && GA
```

Use **GA** in subsequent Termux sessions. The second command also works if
your shell startup file skips the shortcuts. A new phone needs the normal
command installation and a saved CD selection. When changing machines,
use **GA logout** on the old host before switching, then **CD** and **GA**.
GA can run the terminal-only connection for the saved selection. It never
searches other accounts. Use a host you trust with the Google session.

If an earlier GA release printed `GA_MACHINE_CHANGED` after CD succeeded,
run `CD --terminal && GA` in the Termux session where GA is loaded. GitHub
can link the same Codespace to the hosting account's fork. GA verifies the
exact account, machine ID and name, then checks that fork's ID, owner and
upstream relationship with the canonical repository. A real identity change
still blocks the connection. The audit always uses canonical main.

Use `GA` or uppercase `GH` if that name is free. Lowercase `gh` stays
with GitHub. For a phone that already has GA, use `CD --terminal && GA status`
once to refresh the release and register this phone's current CD selection.
The new Bash shortcut loads in a fresh Termux session.

When Antigravity requires sign-in, Termux tries to copy the initial Google
link and open it on Android. Clipboard support depends on Termux:API or
the terminal's OSC 52 support. If Android blocks the action, use the
displayed Google link. Only enter the reply at that same Termux prompt.
Input is hidden and the shortcut never reads the clipboard. Treat the link
as private on devices with shared clipboard history.

Choose a number or an exact Gemini ID from the live list. Enter cancels.
The first item prioritizes max, xhigh, then high reasoning settings and
keeps the provider order within a level. This ranking reflects a preference
for reasoning depth. Availability varies by subscription and trial. GA
excludes orchestrators and third-party models. It waits for your choice.

| Termux | Result |
| --- | --- |
| `GA models` | Refresh the numbered list without starting work. |
| `GA use 2` | Select item 2 from the last verified list. A changed list requires a new selection. |
| `GA best` | Explicitly select the first ranked option. |
| `GA status` | Check worker and watchdog liveness, selected model, phase, main SHA and completed passes. |
| `GA report` | Read private findings with lines, causes, suggested fixes and test ideas. |
| `GA stop` / `GA resume` | Stop or resume on the same available host, retaining progress. |
| `GA logout` | Stop the worker and sign out of the dedicated CLI profile. |

The first activation installs agy under the selected user's private
`~/.local/share/aaris-ga` directory. On a supported Linux host it runs
without inherited credentials, outside the checkout, with Landlock file
restrictions and CLI tools denied. Isolation failure stops activation.
Google receives numbered excerpts of supported source files from the
public Unity-Game-Aris main branch only. A separate bare mirror reads
committed code. No local changes, Unity assets, binaries, LFS payloads or
files over 4 MiB are sent. Large sources are reviewed in chunks, so
cross-file or cross-chunk issues can be missed. Only valid responses count.

The worker checks for updates between reviews, prioritizes changed source
and covers logic, performance and edge cases. It repeats a completed sweep
after one minute. Quota errors pause work with increasing waits. Model errors
require manual selection. A different model starts a fresh review. The
private `audit_reports/BUG_REPORT.md` and progress live under the same GA
directory. Deleting or rebuilding the host can lose that state.

The detached worker can continue after Termux closes. A watchdog restarts
it after a crash with a bounded delay and uses the saved checkpoint. A
stopped Codespace runs no processes. After the phone has registered its
selection, a successful `CD --terminal` or `CD --resume` can restart the
same audit on that selection. Recovery never prompts, changes models or
overrides `GA stop` or `GA logout`. If needed use `GA resume` or `GA` for
sign-in. Codespaces runtime and plan limits apply. Run
`python3 Tools/Codespaces/test_ga.py` for offline tests.

## Resuming on a disposable Codespace

Use `cd` to log in to a hosting account and select or create its Codespace.
Run `cd resume` or `cd --resume` to attach it. Existing shells can run
`cd --resume` to install the update. A newly opened interactive Termux Bash
then also recognizes `cd resume`. Use `cd ./resume` to enter a directory
literally named `resume`.

After the Cloudflare command succeeds, resume reads these external sources:

- The canonical GitHub `main` revision supplies `AGENTS.md`.
- The canonical `state/cd-handoff` branch supplies `HANDOFF.md` for the default
  project. Other repositories or branches use
  `projects/<repository-id>-<sha256-of-branch>/HANDOFF.md` on that branch.
  A project without notes starts with an empty handoff. Agents checkpoint
  project-shareable task notes on this branch. Git history keeps prior notes.
- Private Termux state under `~/.config/aaris-ai/repos/1476186335/work/` keeps
  a checkpoint and the delivered documents per project and branch. The phone
  records observed setup milestones in the operation's private history.
  An unfinished project's Git revision carries over to its replacement host.
  Local Git access, Editor installation and licenses are verified there.

The selected host receives the three data files in
`~/.aaris-handoff/current/`. A verified digest acknowledges the complete
delivery. An interrupted transfer can be retried with the same command.
Only completed external checkpoints survive loss of a machine. Uncommitted
workspace files and unreported terminal activity are outside the checkpoint.

## GitHub-backed handover with CD --resume

```bash
CD --resume
```

The selected new Codespace receives the agent program directly from the reviewed
canonical GitHub commit through the signed bootstrap workflow. The program and
handover protocol are not transferred from the old Codespace. Each new host gets
its own scoped grant. The controller verifies a real `pwd` command through
Cloudflare, with output `/workspaces` and exit code zero, before continuing Git
access, Unity, licensing and LFS setup. An unfinished project operation on the
same host retains its original revision and provisioning journal after agent
renewal.

If the SSH connection drops after a commit or resume request, the controller
reads the same transaction on the selected machine once more. A missing
reply never triggers a second commit. If the read also fails, keep the saved
operation and run `cd --resume` once the connection returns.

During a switch, the old agent might still be reporting a command result.
If an overdue command has no result and the old agent recently checked in,
Termux shows the old and new Codespace names before waiting. Keep the new
one running. If the old one has no work in progress and everything is saved,
stop only the old one at [GitHub Codespaces](https://github.com/codespaces).
Leave `cd --resume` running while you do this.

The phone checks for up to 105 seconds. If the heartbeat timestamp has
stopped advancing for at least 35 seconds, the phone can spend up to another
60 seconds observing the last signal. Only the broker can authorize retirement.
A late result still goes through the selected host's locked journal check.
If the pending handover expires during the wait, a retry on the same machine
requires independent confirmation that the original attempt was aborted before
activation. No new Codespace is created.

If `TERMINAL_PREVIOUS_AGENT_ONLINE` persists, let any old work finish. If the
old machine is idle and all work is saved, stop only that old Codespace and
run `cd --resume` on the same phone. Keep the selected new Codespace running.
For `TERMINAL_PREVIOUS_JOB_PENDING`, wait for the job to finish before resuming.
Both outcomes preserve the saved selection, credentials and job evidence.

When an unreachable predecessor has blocked handover with expired claims,
`CD --resume` uses the broker's independent detachment protocol. It does not need
the old hosting account, old SSH access or proof from a suspended account. It
requires an exact authenticated candidate, registry generation, stale heartbeat
and expired-claim snapshot. It permanently fences that old generation, retains
running jobs as `outcome_unknown`, and abandons unclaimed queued jobs without
executing them. It never replays that work on the new host. Fresh claims, a live
heartbeat, changed evidence or a same-machine running process still block the
handover. Detachment does not prove the old process stopped.

If a reply is lost, another `CD --resume` continues the exact saved transaction,
detachment snapshot and probe ID. A pending candidate for an obsolete selection
can be retired only after the broker verifies it was aborted before becoming
active. No predecessor login is opened as a fallback. Valid saved access to the
new host and canonical repository is still required; GitHub cannot install an
agent in an account that is itself suspended or inaccessible.

A fresh `CD` login for the same machine also takes effect on resume when its
agent is still healthy. The controller uses the newly authorized hosting
profile and the original creation receipt for the exact machine and owner.
Full resume verifies the new terminal with a Cloudflare `pwd` before publishing
the hosting credential for power control or starting project setup.

The first update uses the pinned installer in the release instructions.
Subsequent `CD --resume` invocations follow `termux_release.json` automatically.

### Start the saved Codespace before agent installation

`CD --resume` and `CD --terminal` use the saved hosting authorization to bring
the selected Codespace online before requesting an agent grant. An already
`Available` machine is reused. For a stopped minimal Codespace created by the
controller, the bootstrap checks the original selection receipt, current
machine and owner IDs, canonical repository, devcontainer and definite clean
Git-state metadata. Its original creation identity is independent of the new
handover transaction ID and bootstrap release.

Startup review compares the minimal configuration and saved-agent recovery
hook with the reviewed GitHub source. A reported Git ref is treated as a ref;
the supported canonical `main` branch is resolved before reviewing the complete
creation-to-main commit interval, including merges. Branch review is bounded
to 64 commits and requires both startup files to match at every commit. Larger
or incomplete intervals require review; an exact canonical commit ref uses
its own startup files directly.
These provider fields and repository checks are startup authorization evidence,
not a measurement of the stopped machine's on-disk bytes. Unknown/full startup
configurations, dirty or missing Git-state evidence, identity mismatches and
changed startup files remain explicit review failures. The fixed
`startup_review` field identifies that condition without exposing raw metadata.

GitHub can also report literal `HEAD` for a selected detached checkout. That
value stays unresolved; it is never replaced with remote `main`, remote `HEAD`
or the saved creation SHA. For this case, the owner's requested lifecycle start
uses the exact original minimal-host creation receipt, reviewed creation source,
fresh machine/owner/repository identity, definite clean metadata and integer
ahead/behind counters that are both zero. These checks authorize waking that
selected host; they do not identify its current on-disk commit.

The bootstrap sends one START request and reconciles accepted or uncertain
responses through reads. Once GitHub reports `Available`, every bootstrap with
a saved creation receipt runs a fixed read-only SSH probe before requesting
OIDC or an agent grant. This includes an already-running host and every retry,
so a previous verification failure cannot be skipped after START succeeds.
The probe reads the actual local commit and hashes the regular, non-symlink
startup files without running them or modifying the checkout. The commit must
belong to canonical main history and the startup bytes must match the reviewed
source. Missing, changed or unconfirmed data stops the new grant; it never
triggers a reset, checkout or overwrite. This check protects the new grant and
does not retroactively attest the lifecycle hook that START may already run.

The signed agent installation follows successful local verification. Only the
later completed Cloudflare `pwd` establishes terminal control; provider
availability alone does not. The same full resume then continues project
setup. No previous hosting account supplies code or credentials, and this path
does not create another Codespace or open sign-in.

If an earlier completed workflow proves it failed before requesting any agent
grant and its create/start outcomes are resolved, a later resume may make one
new bootstrap attempt for that same selection. It retains the failed receipt,
original source and project pins. An unknown create, start, dispatch or grant
outcome must first be reconciled; it cannot authorize a replacement attempt.

## Terminal only with the saved account

After installing the reviewed release that supports this option, run:

```bash
CD --terminal
```

The command reuses the exact saved Codespace and existing hosting and
canonical-owner credentials. It performs the authenticated agent preparation,
handover and connection publication, then returns before Git bridge setup,
Unity installation, licensing or LFS hydration. It does not create a Codespace
or start a browser login. Missing or expired authorization is reported as a
specific prerequisite failure; it is never replaced with an interactive login.
The saved private receipts and original operation identity survive retries.

If the selected broker needs this terminal protocol, the command upgrades that
same Worker with the phone's saved Cloudflare authorization. It preserves the
Durable Object namespace, bindings, secrets and original deployment receipt.
It never starts a Cloudflare account switch. A missing saved Cloudflare profile
or expired permission is reported without opening login.

A previously connected session is checked against the broker's current
selection, generation, heartbeat and expiry. A stale or expiring session on
the same host receives one new signed bootstrap transaction, while the old
operation, credentials, pending command evidence and Unity setup journal remain
intact. Retries resume that renewal. A stopped legacy Codespace must still pass
the existing startup review; this command does not bypass that gate or claim
that a suspended or inaccessible account can be restarted automatically.

Both `CD --terminal` and `CD --resume` follow the reviewed
`Tools/Codespaces/termux_release.json` channel. Earlier installed launchers
recognize only `--resume`, so the first update must install the reviewed
release before invoking `--terminal`. Use the pinned installer and its published
SHA-256 from the release instructions. The installer preserves the phone's
saved account profiles and receipts. Subsequent `CD --terminal` calls update
through the same channel without starting an account switch.

The agent's program, installer and startup hooks remain in the canonical
GitHub repository. For a newly selected and already authorized Codespace,
`CD --terminal` automatically installs its authenticated agent through the
signed canonical bootstrap workflow. It obtains the program from GitHub;
it does not copy the old Codespace's local installation or credentials.
The minimal and full devcontainer startup hooks resume only an existing saved
session. The full hook attempts terminal recovery before optional GUI startup,
and a recovery failure leaves desktop startup available. A new machine or an
expired session still requires the signed bootstrap command; the startup hook
does not mint a grant or approve itself. Private tokens, terminal command
output and screenshots must remain outside this public repository. A saved
handover result establishes that the installation succeeded at that time;
current control still requires a fresh heartbeat and a completed, exit-zero
terminal command through Cloudflare.

### Explicitly detach an unreachable predecessor

Normal `CD --terminal` preserves the existing drain safeguards. An ordinary
host change with no unfinished predecessor jobs does not need another flag.
Normal full `CD --resume` already includes the authorized independent recovery
described above. To connect only the terminal when an unreachable predecessor's
expired jobs block handover, the explicit terminal-only recovery command is:

```bash
CD --terminal --detach-stale
```

This opt-in lets the authenticated broker inspect the exact old generation,
the pending candidate, the saved claims and the heartbeat before retiring the
stale connection. The broker refuses fresh/live claims or mismatched evidence.
It permanently fences the detached generation against further dispatch,
archives the original job records, records expired running work as
`outcome_unknown`, and records unclaimed queued work as `abandoned_queued`.
It does not mark either category completed or replay it on the new machine.

Detaching is a control-plane decision. The old Codespace process may still be
running or may have stopped without reporting its result; this command cannot
prove which. Keep those unknown outcomes for inspection before repeating any
related operation. The explicit flag is required in terminal-only mode; full
`CD --resume` includes this recovery. If its response is lost, later retries
reconcile the exact saved authorized
intent, even when the flag is omitted; they do not submit a different snapshot.
The option also retains terminal-only/no-login behavior, and
`cd --terminal --detach-stale` is its interactive lowercase equivalent.

If a different Codespace has been selected while an older candidate remains
pending, the controller may retire that candidate only after the authenticated
broker confirms a pre-commit abort and that the candidate never became active.
It preserves the old journal and credentials. An active candidate, uncertain
abort or pending detachment must be reconciled before continuing.

## Change the project repository

`MAIN` verifies the saved repo and branch. With an explicit repo and branch,
it verifies the new GitHub owner, repository ID, branch and Unity version file
before saving the selection. Omit the branch to use `main` for a different repo.
To explicitly restore the default, run:

```bash
MAIN sundamunda299-rok/Unity-Game-Aris main
```

The next project setup started with `CD --resume` uses the saved game-source
selection. It reuses the Codespace owner and machine that `CD` saved. An
in-progress project setup finishes against its recorded revision.
Choose a backup that can fast-forward the current Unity checkout.
The existing signed bootstrap and minimal devcontainer use the reviewed
runtime repository above.

## What CF verifies before saving the Cloudflare account

1. Authorize Cloudflare through the phone flow. Select the intended account
   when the authorization exposes several accounts.
2. Deploy the candidate from the installed immutable runtime. Upload the
   broker probe key hash and any missing watch key hash with the Worker code
   in one deployment. Preserve an existing watch key.
3. Check the deployed version through the authenticated broker probe, including
   the random challenge, Durable Object storage, operation and source revision.
   If the version is still reaching Cloudflare's HTTPS endpoint, retry this
   check against the same deployment within a 90-second overall deadline.
   Each proof has a maximum 12-second wall-clock allowance and a 16 KiB
   response limit. A later `CF` rechecks the recorded deployment if verification
   is still pending.
4. Save the verified Cloudflare account on the phone. `CD --resume` handles
   the GitHub variables and Codespace agent handover when the owner requests it.

A candidate can exist while the old connection remains selected. This is a
staging and recovery mechanism, not a three-account rotation system. There
is no requirement to save three API tokens or Unity passwords in a vault.

After selection changes, an old Worker can still physically exist. A
`previous_connection` record with `selected=false` means the controller no
longer selects that connection; it does not prove that every old Worker was
deleted or an unreachable agent stopped. If retirement cannot be verified,
its receipt remains `PENDING`. Even `AGENT_HANDOVER_VERIFIED` records the
specific same-machine handover, not global cleanup across accounts.

### Cloudflare ready while Codespace is unavailable

`CF_READY_CODESPACE_PENDING` records the new, verified Cloudflare endpoint on
the phone. `MAIN` can verify the project account independently. When the owner
runs `CD --resume`, it verifies the selected Codespace and publishes its
broker settings to GitHub after the handover. The previous Codespace connection
stays selected until that handover succeeds.

### Recover an already deployed broker whose HTTPS check is pending

`AARIS_CF_DEPLOY_PASSED` confirms the deployment step. It does not establish
that the phone has completed the separate authenticated storage check.
`CF_EDGE_VERIFICATION_PENDING` preserves that deployment for the next `CF`.
The controller reuses its saved receipt, operation, account, source revision
and original probe credential; it does not deploy again or start another login.

The verifier distinguishes DNS, TLS, timeout, connection, invalid JSON,
invalid encoding and oversized-response failures using fixed diagnostic
categories. If an HTTP response was received, its status is retained even
when its body cannot be accepted. Older reports with `http_status=0` cannot
distinguish those cases; zero is not an HTTP status returned by Cloudflare.
Raw response bodies, exception messages and credentials remain private.

The network proof runs in an isolated helper process. Its parent supervises
the remaining deadline and stops only that owned helper on timeout or
cancellation, so an unresponsive native resolver cannot hold the controller
inside its network call. The credential and challenge travel over private
standard input, never command-line arguments or public logs.

For recovery, use the install/update block above with its final `cf` argument
changed to `cf --resume` **before running the block**. This installs the updated
commands and resumes only the saved operation; if it already finished, the
option refuses to start a fresh switch. Plain `CF` also resumes an unfinished
operation, but starts a new authorization after completion. The compatible migration recognizes the
reviewed predecessor controller and matching pending-deployment receipt. It
advances only the local controller revision, while keeping the Worker source,
account, operation and saved credential. A completed or unrelated operation
does not qualify for this recovery. Missing original credentials cause an
explicit refusal; the verifier does not generate a new key for an existing
deployment.

Successful public `/health` responses are useful reachability evidence. The
controller still requires `/broker/check` to prove the saved credential,
fresh nonce, Durable Object storage, protocol, exact source and deployment
operation. TLS and redirect checks remain enforced. A network outage or a
provider limit can still leave verification pending; repeated redeployment
does not resolve those failures.

## What CD does, in the required order

Plain `CD` first opens GitHub's official device approval page in the Android
browser. Use the GitHub account that should host the Codespace. Enter the
one-time code from Termux when GitHub asks for it. The hosting login has its
own private phone profile. The canonical repo owner's GitHub profile is used
later during the project setup.

`CD` lists the authorized user's machines and verifies ownership. It selects
an eligible Codespace on the canonical repository or the hosting account's
verified `Unity-Game-Aris` fork. Available machines take priority, with the
most recently used machine first within that group. The success message
includes the actual GitHub state, including when a selected machine is stopped.

If there is no eligible machine, `CD` calls GitHub once to create a minimally
configured Codespace owned by the hosting account. It uses the reviewed
canonical devcontainer at the installed immutable revision and a unique
`aaris-setup-<random>` display name. When GitHub returns a verified creation,
plain `CD` saves the account and exact machine and displays Codespaces account
connected. The saved phase is `CODESPACE_ACCOUNT_CONNECTED`. A new machine can be `Provisioning` at this
point. If the create response was lost, rerunning `CD` checks the existing
request by its saved display name before reporting success.

### Continue with CD --resume

Run `CD --resume` to connect the Cloudflare terminal and continue project
setup. It uses the saved hosting profile and machine. If hosting selection is
unfinished, it completes that step first. The signed bootstrap verifies the
exact machine's command path and saves `AGENT_READY` before any GitHub broker
variable publication or project-specific authentication, Git bridge, Unity,
and LFS setup. It automatically starts the saved stopped host after the
[startup review](#start-the-saved-codespace-before-agent-installation).
An unverified startup configuration returns
`TURBO_EXISTING_STARTUP_REVIEW_REQUIRED` with a fixed review reason.

After the terminal handover, the same command continues project setup. The
handover receipt survives project failures and is visible in `CD --status` as
`terminal.handover_verified` for the exact machine. Subsequent setup errors
include `terminal_handover=VERIFIED` in the copy box. The Cloudflare management
connector checks the current heartbeat and command result independently.
Rerun `CD --resume` to retry the saved setup. A compatible controller update
keeps the operation ID, machine and pinned bootstrap and project commits.

The Codespace starts from the reviewed runtime, and the project source comes
from the repo and branch saved by `MAIN`. The deploy private key is generated
inside the selected Codespace. The phone registers only its public key with
the selected repository and retains the project-owner token. The key, remote,
SSH alias, and installed Git helper are scoped by repository ID. For the
default repo, the helper is
`~/.local/share/aaris-git/repos/1476186335/canonical_git.sh`.

Before installing that bridge, the controller discovers exactly one matching
Unity checkout under `/workspaces`, verifies its repository remote, and passes
its actual root explicitly. A verified Unity checkout can use any eligible directory name. No automatic
folder rename or historical-folder preference is used. Read-only Git status
and deploy-key verification also work on the detached immutable checkout
created by a SHA-pinned Codespace.

After the private bridge has passed its transaction checks, provisioning
runs as a detached process on that exact machine:

```mermaid
flowchart TD
    A["Verified Editor 6000.3.26f1"] --> B["Pinned canonical Git and LFS"]
    A --> C["Same-machine Unity login and license"]
    B --> D["Verify payload size and SHA256"]
    C --> E["Verify current auth and license"]
    D --> F["Project ready to open"]
    E --> F
```

### 1. Verify or finish the Editor installation

Before source hydration, verify Unity **6000.3.26f1**. A valid existing Editor
is reused. A new installation must finish through the official installer,
report the expected executable version, contain required Editor files and
have its durable completion marker. Merely finding an executable left by
an interrupted install is insufficient.

The existing project-discovery SSH call also reads the container OS. Ubuntu
22.04 continues immediately. If Alpine and the creation log confirm GitHub
started a recovery container, interactive `CD --resume` offers a normal rebuild
of the selected machine using the saved hosting account. The prompt explains
that the project under `/workspaces` survives and changes outside it are cleared.
The controller checks the selected numeric machine, owner, devcontainer and
startup hook before offering the rebuild. It saves the request before contacting
GitHub. An interrupted phone session resumes by reading the same request.
Each invocation monitors the same request for up to eight minutes, including
when the phone resumes an older receipt. It reports GitHub state changes and
allows up to a minute for SSH to verify the guest after GitHub says Available.
Transient read failures stay inside the monitor. Ctrl+C or a pending result at
the deadline leaves the receipt resumable without issuing another rebuild. A new recovery log after a rebuild is reported as a
provider build failure. Once Ubuntu is observed on the same machine, the
controller uses a fresh signed terminal handover and the original pinned game
revision. A different distribution or missing recovery evidence calls for
inspecting the creation log.

The current provisioning path expects Ubuntu 22.04 and installs required
packages in sequence. The transactional bridge does not launch a competing
detached GUI package installer. Editor installation and LFS work share a
heavy-operation lock. The updated devcontainer hooks initialize Git LFS with
skip-smudge and do not start a separate LFS-first download. These hooks do
not control every GitHub-platform clone step before the container starts.

### 2. Hydrate the pinned canonical source

Only after `editor_ready` does the provisioner fetch the pinned game revision
and inventory its LFS pointers. It downloads the target revision's missing
objects with `lfs.concurrenttransfers=1`, before changing the working
checkout. It then permits only a safe fast-forward, performs explicit LFS
checkout, and checks every target payload's declared size and SHA256.
Historical `git lfs fetch --all` is not part of this setup.

LFS configuration uses `git lfs install --local --skip-smudge --skip-repo`.
This installs repository-local filters while preserving existing hooks and
`core.hooksPath`, including the Codespaces `post-commit` hook that can conflict
with ordinary LFS hook installation. Setup explicitly fetches and checks out
the pinned payloads. A custom pre-push hook retains its existing behavior;
later asset publication must use a verified LFS-aware hook or explicit
`git lfs push` before publishing Git refs.

If setup pauses at `SOURCE_FETCH`, inspect its recorded `step` and corresponding
private command log. That phase also covers LFS configuration after a successful
Git fetch; `COMMAND_FAILED` alone does not establish an authentication failure.

Disk preflight accounts for the LFS object cache, materialized working files,
largest temporary object, normal Git files, safety margin and available
inodes. Single-stream transfers reduce competing disk work; they do not
remove the storage required for both the cache and the working copy. A
failed download can be retried without automatically deleting the existing
Editor, assets or cache.

Preservation rules apply throughout:

- Dirty tracked source, divergent history, hidden tracked-file flags and an
  existing Editor on this project pause automatic synchronization.
- Existing modified tracked and nonignored untracked entries are fingerprinted
  and checked. `git merge --ff-only --no-overwrite-ignore` also refuses an
  ignored untracked file collision instead of replacing it.
- The process never automatically resets, cleans, stashes, creates a worktree,
  force-checks out files or resolves a merge conflict.

A pause preserves the user's work; it does not mean that work was included
in canonical main. Resolve the reported source conflict deliberately, then
resume the same operation.

### 3. Complete Unity authorization while LFS continues

Once the Editor is ready, the phone can run the known four-step recovery
flow while source download/verification continues remotely:

1. Check the exact selected Codespace and SSH/Python access.
2. Prepare the immutable reviewed Unity helper on that machine.
3. Start or reattach its single detached login session.
4. Wait for the fresh official Unity HTTPS link or already-valid completion.

Open the fresh link on the phone, sign in and approve it when requested.
Android opening/copying is a convenience, not proof that authorization
completed. A phone app switch or SSH interruption reconnects to the same
remote session rather than starting another CLI login. The actual Unity
provider session expiry controls renewal; the old artificial 420/570-second
whole-login deadlines are removed. Expired sessions receive a fresh link.
Individual network/SSH calls still have bounded transport timeouts.

Secure credential storage is the default. If the CLI reports that secure
storage is unavailable, the helper returns
`UNITY_SECURE_STORAGE_UNAVAILABLE` with exit **26**. The controller then
explains the limitation and asks once for explicit consent to
owner-restricted **unencrypted file-based credential storage on that exact
Codespace**. Only an affirmative answer enables
`AARIS_UNITY_INSECURE_STORAGE=1`, and that consent is saved privately for the
selected machine. It is not silently applied to a different Codespace.

If approval or activation remains incomplete, state is
`WAITING_FOR_UNITY_LOGIN`. Repeating `CD --resume` resumes the same setup. The
remote source step may already be finished. No password/serial vault, copied
license file or authorization bypass is used. Fresh auth **and** license
checks on the selected machine are required for success.

### 4. Report readiness accurately

`COMPLETE` requires verified Editor, exact pinned canonical source with valid
LFS payloads, and current same-machine license status. `ready_to_open=true`
means those setup prerequisites passed. The provisioner reports
`project_opened=false`: it does not automatically import/open a project or
stop an existing Editor. Scene import, GUI rendering, Play Mode and Android
module/build validation need their own subsequent evidence.

## State, versions and interruptions

The phone stores private operation receipts under
`~/.config/aaris-ai/repos/1476186335/operations`. Installed command releases live under
`~/.local/share/aaris-termux/repos/1476186335/releases/<SOURCE_SHA>`. All mutating aliases
share `~/.config/aaris-ai/switch.lock`; the lock inode is retained. A busy invocation does
not kill another process or remove its lock.

Runtime and game revisions are recorded separately:

| Field | Meaning |
| --- | --- |
| Runtime `source_sha` / installed `SOURCE_SHA` | Original operation implementation / currently installed reviewed release. |
| Operation `runtime_sha` | Compatible reviewed controller selected for the saved operation. |
| Operation `bootstrap_source_sha` | Reviewed bootstrap release pinned before dispatch; existing dispatched attempts retain their original runtime. |
| Operation `provision_runtime_sha` | Reviewed version of the remote provision helper bundle, when selected. |
| Operation `project_sha` | Game revision of the repo and branch pinned by the operation. |
| Provisioner's `--source-sha` / state `source_sha` | The game revision passed from `project_sha`, not the runtime release SHA. |

Compatible `CD --resume` and `CD --terminal` updates can advance the controller under the reviewed
journal contract while preserving the original source and pinned game revision.
New setup journals record the current controller contract immediately, including
when a saved selection pins an older bootstrap source. The reviewed `2ae2d54`
release and its exact controller blob can also resume an already-saved journal
that lacks that marker. An explicit different contract is never overwritten by
source compatibility. These updates preserve the selected host, credentials,
operation identity and any existing dispatch or commit evidence.
Unsupported receipts require explicit migration review. CF retains its original
Worker identity and uses only its separately reviewed compatibility paths.

Before the first bootstrap dispatch, the controller pins the currently
installed reviewed release separately as `bootstrap_source_sha`. This allows
startup fixes to reach a selection saved by an older release while keeping
its original `source_sha` and `project_sha`. Once a dispatch may have occurred,
that bootstrap pin is immutable. Failure receipts must match the same pin;
older dispatched journals without the field continue using their original
source. Staged private credentials carry only the verified selected-host
receipt needed for startup alongside the existing scoped credentials.

The controller installs the small provision bundle under
`~/.local/share/aaris-provision/<operation>/releases/<runtime SHA>` and records
`provision_runtime_sha` only after successful verification. Both start and
status use that selected version. Existing files must match the reviewed
bundle; legacy bundles remain intact. Receipts without a version selector
continue to address their legacy helper path. The normal remote locks attach
to existing work instead of starting a competing provisioner. Updating the
helper does not change the operation's pinned game revision.

The remote provision journal and heavy runtime are private subdirectories
of the project's actual Git directory under `/workspaces`:
`aaris-provision` and `aaris-runtime`. They are outside tracked source.
Temporary per-operation logs live under private `/tmp` paths. New runtime
storage is persistent in the workspace; an already-verified legacy Editor
in the user's home can also be reused and reports that storage location.
The small provision helper bundle can be reconstructed if absent after a
rebuild. Remote helper and deploy-key paths are resolved through the
effective user's passwd home, avoiding a mismatched inherited `$HOME`.
A rebuilt machine must still revalidate its current environment,
bridge, license and runtime; persistence is not a claim of a tested live
rebuild or transferable Unity authorization.

Ctrl+C stops the phone monitor and saves its operation. Reissue `CF` for
Cloudflare, `CD` for hosting selection, or `CD --resume` for project setup.
Detached provisioning can continue during the
pause. The controller reuses the same operation, approved profile and
verified setup, and can resume an interrupted Node download. It checks the
original deployment or workflow before taking another action if a remote
reply was lost. A Cloudflare approval code may expire while the phone is
paused. The next CF issues a fresh code if authorization is still needed.

`CD --status` reads the recorded result and attempts a remote status query.
It is not a second installer. If the remote query fails, its last saved
state is not proof that the process is currently alive; reconnect and
resume the original command. Codespace shutdown, quota and network failures
can still prevent progress.

## Progress and safe error reports

The scripts show stages and measured elapsed time; long downloads do not
have a five-second whole-task deadline or a fabricated percentage. Retries
are bounded for individual retryable operations. Login prompts and expired
permissions still require the owner's actual authorization.

On failure, the copyable error box contains canonical repository/branch,
failed step, fixed reason code, exit/HTTP code when known, and up to **15
allowlisted recent events**. Raw stderr, tokens, arbitrary exception text,
private JSON and OAuth links are excluded. Login URLs are displayed only
in the owner's phone login flow, outside that box. Share the safe box for
diagnosis; do not paste private logs or authorization links into chat,
GitHub Issues, public Actions logs or commits.

The upgrade resumes supported older CF operations that stopped during guest
package setup, Cloudflare approval, authenticated verification of a recorded
deployment, or the GitHub Actions variable read immediately after broker
verification. A resumed operation keeps its original
ID and pinned Worker source. When a deployment was recorded, the controller
repeats its authenticated check. GitHub Actions variable reads use the REST API
when `CD --resume` continues the Codespace handover.

An uncertain workflow dispatch or remote commit is reconciled using its
operation ID before another request. Optional cleanup has its own pending
receipt. Network loss does not justify deleting a journal, broad `pkill`,
resetting source or asserting that the remote action never happened.

If a completed bootstrap fails before requesting any agent grant, a
trusted receipt from the exact owner-authorized workflow can prove that a
Codespace create/start request was rejected (for example, an HTTP 403 quota
denial) or resolved to a known machine. The controller then closes that
failed setup attempt and keeps the verified hosting selection. Another plain
`CD` can select a new hosting account. If create, start or
grant acceptance is uncertain, the operation remains in recovery with its
receipts and credentials intact. Missing output, a cancelled workflow or an
uncorrelated log marker cannot authorize cleanup or another create request.

## Validation and implementation references

Local tests exercise mocked providers and real temporary Git/LFS fixtures.
They cover ordering, detached-operation attachment, retained locks,
interruption boundaries, candidate/commit state, source preservation
(including ignored-file collisions), LFS corruption/pointer detection,
secure-storage exit 26, session expiry and four-step phone behavior. Migration
fixtures also execute the real Git bridge against an isolated SSH host to
verify the scoped key, old-key preservation, exact project path, stable
repository IDs, detached inspection and refusal of unrelated machines. They
do not install Unity or activate a real license, execute a real phone
PRoot deployment, prove live Cloudflare/GitHub access, or render the game.

Relevant suites can be run locally without credentials:

```bash
python3 Tools/Codespaces/test_provision_codespace.py
python3 Tools/Codespaces/test_switch_controller.py
python3 Tools/Codespaces/test_selected_host_startup.py
python3 Tools/Turbo/test_bootstrap_transaction.py
python3 Tools/Codespaces/test_broker_verification.py
python3 Tools/Codespaces/test_git_bridge.py
```

The integration workflow also runs the transaction and Cloudflare protocol
suites. Report the actual suite results separately from a later live test.
Live readiness needs the exact selected machine, current authenticated
broker command result, provision state, current license checks and—when
requested—real Editor/scene/build evidence.

Implementation entry points:

- [Command installer](../Tools/Codespaces/install_termux_commands.sh),
  [interactive functions](../Tools/Codespaces/termux_functions.sh) and
  [shared controller](../Tools/Codespaces/switch_controller.py).
- [Cloudflare phone runner](../Tools/Codespaces/termux_cf_runner.sh) and
  [transaction installer](../Tools/Turbo/transaction_install.py).
- [Detached provisioner](../Tools/Codespaces/provision_codespace.py),
  [Editor installer](../Tools/Codespaces/install_unity.sh) and
  [LFS verifier](../Tools/Codespaces/verify_lfs.py).
- [Four-step phone login](../Tools/Codespaces/termux_unity_login_recover.sh)
  and [same-machine login sessions](../Tools/Codespaces/mobile_license.py).
- [Canonical Git bridge reference](CANONICAL_CODESPACE_GIT_SYNC.md) and
  [Turbo command-channel reference](AARIS_TURBO_TERMINAL.md).
