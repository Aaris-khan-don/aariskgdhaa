#!/usr/bin/env python3
"""Replicate Git refs and missing Git LFS objects to the Aaris backup repository."""

import concurrent.futures
import hashlib
import http.client
import json
import os
import re
import shlex
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path


SOURCE = "https://github.com/sundamunda299-rok/Unity-Game-Aris.git"
BACKUP = "https://github.com/Aaris-khan-don/aariskgdhaa.git"
BACKUP_SSH = "ssh://git@ssh.github.com:443/Aaris-khan-don/aariskgdhaa.git"
GITHUB_HOST_KEY = (
    "[ssh.github.com]:443 ssh-ed25519 "
    "AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl"
)
SOURCE_ID = "1476186335"
SNAPSHOT_PREFIX = "aaris-backup-snapshots/"
REF_SCOPES = ("refs/heads/*", "refs/tags/*")
GIT_OID = re.compile(r"[0-9a-f]{40}")
LFS_OID = re.compile(r"[0-9a-f]{64}")
LFS_HEADERS = {
    "Accept": "application/vnd.git-lfs+json",
    "Content-Type": "application/vnd.git-lfs+json",
    "User-Agent": "git-lfs/3.6.1",
}
BATCH_SIZE = 100
MAX_STAGED_BYTES = 250_000_000


class BackupError(Exception):
    """An error safe to print in a public workflow log."""


def git(*args, cwd=None, capture=True, check=True, input_text=None):
    result = subprocess.run(
        ["git", *args], cwd=cwd, text=True, input=input_text,
        stdout=subprocess.PIPE if capture else None, stderr=subprocess.PIPE,
        check=False,
    )
    if check and result.returncode:
        error = result.stderr.lower()
        categories = (
            "quota", "budget", "bandwidth", "permission denied", "workflows permission",
            "not found", "non-fast-forward", "atomic", "403", "429",
        )
        detail = ", ".join(word for word in categories if word in error)
        raise BackupError(f"git {args[0]} exited {result.returncode}" + (f" ({detail})" if detail else ""))
    return result


def remote_refs(remote):
    output = git("ls-remote", "--refs", remote, *REF_SCOPES).stdout
    return {ref: oid for oid, ref in (line.split("\t", 1) for line in output.splitlines())}


def is_ancestor(repo, older, newer):
    if older == newer:
        return True
    if git("cat-file", "-e", older, cwd=repo, check=False).returncode:
        return False
    result = git("merge-base", "--is-ancestor", older, newer, cwd=repo, check=False)
    if result.returncode > 1:
        raise BackupError("Could not compare branch histories")
    return result.returncode == 0


def fetch_missing_tips(repo, remote, tips):
    missing = sorted({oid for oid in tips if git("cat-file", "-e", oid, cwd=repo, check=False).returncode})
    if missing:
        git("fetch", "--no-tags", "--refmap=", remote, *missing, cwd=repo)


def snapshot_ref(ref, oid):
    ref_directory = "/".join(ref.split("/")[:2])
    ref_hash = hashlib.sha256(ref.encode()).hexdigest()[:20]
    return f"{ref_directory}/{SNAPSHOT_PREFIX}{ref_hash}/{oid}"


def ref_conflicts(ref, refs):
    return any(other.startswith(ref + "/") or ref.startswith(other + "/") for other in refs)


def plan_updates(repo, source_refs, backup_refs):
    updates = {}
    for ref, oid in sorted(source_refs.items()):
        previous = backup_refs.get(ref)
        if previous == oid:
            continue
        branch = ref.startswith("refs/heads/")
        can_create = previous is None and not ref_conflicts(ref, backup_refs)
        can_advance = previous is not None and branch and is_ancestor(repo, previous, oid)
        if can_create or can_advance:
            updates[ref] = oid
            continue
        preserved = snapshot_ref(ref, oid)
        print(f"Name or history differs on backup for {ref}. Saving the source tip at {preserved}.")
        if (existing := backup_refs.get(preserved)) not in (None, oid):
            raise BackupError(f"An existing snapshot ref has a different object ID: {preserved}")
        if existing is None:
            updates[preserved] = oid
    return updates


def retained_tips():
    ref = os.environ.get("PUSH_REF", "")
    if not ref.startswith(("refs/heads/", "refs/tags/")):
        return []
    revisions = (os.environ.get("PUSH_SHA", ""), os.environ.get("PUSH_PREVIOUS_SHA", ""))
    return [(ref, oid) for oid in dict.fromkeys(revisions) if GIT_OID.fullmatch(oid) and oid != "0" * 40]


def retain_push_tip(repo, ref, oid, source_refs, backup_refs, updates):
    if oid in (source_refs.get(ref), backup_refs.get(ref)):
        return
    fetch_missing_tips(repo, "origin", [oid])
    if ref.startswith("refs/heads/"):
        if any(is_ancestor(repo, oid, tip) for tip in (source_refs.get(ref), backup_refs.get(ref)) if tip):
            return
    preserved = snapshot_ref(ref, oid)
    if (existing := backup_refs.get(preserved)) not in (None, oid):
        raise BackupError(f"An existing snapshot ref has a different object ID: {preserved}")
    if existing is None:
        git("update-ref", preserved, oid, cwd=repo)
        updates[preserved] = oid
        print(f"Retained the pushed revision at {preserved}.")


def inventory(repo):
    result = git(
        "-c", "lfs.fetchinclude=", "-c", "lfs.fetchexclude=",
        "lfs", "ls-files", "--all", "--json", cwd=repo,
    )
    listed = json.loads(result.stdout)["files"]
    objects = {}
    for entry in listed:
        oid, size = entry["oid"], entry["size"]
        if not LFS_OID.fullmatch(oid) or type(size) is not int or size < 0:
            raise BackupError("Git LFS returned an invalid pointer")
        if objects.setdefault(oid, size) != size:
            raise BackupError("Git LFS returned conflicting sizes for the same object")
    return list(sorted(objects.items()))


def request(operation, label):
    for attempt in range(4):
        try:
            return operation()
        except urllib.error.HTTPError as error:
            message = f"HTTP {error.code}"
            response = error.read(8192).decode(errors="replace").lower()
            error.close()
            for term in ("bandwidth", "quota", "budget"):
                if term in response:
                    message += f" ({term})"
                    break
            if error.code not in (429, 500, 502, 503, 504):
                raise BackupError(f"{label}: {message}") from None
        except (OSError, ValueError, KeyError, http.client.HTTPException) as error:
            message = type(error).__name__
        if attempt < 3:
            time.sleep(2 ** attempt)
    raise BackupError(f"{label}: {message}")


def download_actions(remote, entries, *, allow_missing=False):
    body = {
        "operation": "download",
        "transfers": ["basic"],
        "objects": [{"oid": oid, "size": size} for oid, size in entries],
    }

    def get_response():
        req = urllib.request.Request(
            f"{remote}/info/lfs/objects/batch",
            data=json.dumps(body).encode(), headers=LFS_HEADERS, method="POST",
        )
        with urllib.request.urlopen(req, timeout=60) as response:
            return {item["oid"]: item for item in json.load(response)["objects"]}

    items = request(get_response, "LFS batch request")
    actions = {}
    for oid, size in entries:
        item = items.get(oid, {})
        error = item.get("error")
        if error:
            error_code = str(error.get("code"))
            if allow_missing and error_code == "404":
                continue
            raise BackupError(f"LFS object {oid[:12]} returned error code {error_code}")
        action = item.get("actions", {}).get("download", {})
        if item.get("size") != size or not action.get("href", "").startswith("https://"):
            raise BackupError(f"No valid LFS download was offered for object {oid[:12]}")
        actions[oid] = action
    return actions


def read_payload(action, oid, size, destination=None):
    def download():
        req = urllib.request.Request(action["href"], headers=action.get("header", {}))
        with urllib.request.urlopen(req, timeout=90) as response:
            digest = hashlib.sha256()
            total = 0
            output = destination.open("wb") if destination else None
            try:
                while block := response.read(1024 * 1024):
                    total += len(block)
                    if total > size:
                        raise BackupError(f"LFS object {oid[:12]} exceeded its pointer size")
                    digest.update(block)
                    if output is not None:
                        output.write(block)
            finally:
                if output is not None:
                    output.close()
        if total != size or digest.hexdigest() != oid:
            raise BackupError(f"LFS object {oid[:12]} failed SHA-256 or size verification")

    request(download, f"LFS object {oid[:12]}")


def upload_batch(repo, entries):
    source_downloads = download_actions(SOURCE, entries)
    stage = {}
    for oid, size in entries:
        path = repo / "lfs" / "objects" / oid[:2] / oid[2:4] / oid
        path.parent.mkdir(parents=True, exist_ok=True)
        read_payload(source_downloads[oid], oid, size, path)
        stage[oid] = path
    git(
        "-c", "lfs.concurrenttransfers=4", "lfs", "push", "--object-id",
        "backup", "--stdin", cwd=repo, input_text="".join(f"{oid}\n" for oid in stage),
    )
    downloads = download_actions(BACKUP, entries)
    for oid, size in entries:
        read_payload(downloads[oid], oid, size)
        stage[oid].unlink()
    byte_count = sum(size for _, size in entries)
    print(f"Transferred and SHA-256 verified {len(entries)} new LFS objects ({byte_count:,} bytes).")


def sync_lfs(repo):
    objects = inventory(repo)
    groups = [objects[i:i + BATCH_SIZE] for i in range(0, len(objects), BATCH_SIZE)]
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
        remote = list(pool.map(lambda batch: download_actions(BACKUP, batch, allow_missing=True), groups))
    needed = [
        entry for batch, downloads in zip(groups, remote)
        for entry in batch if entry[0] not in downloads
    ]
    print(f"LFS objects available on backup: {len(objects) - len(needed)}/{len(objects)}")
    if not needed:
        return
    # An empty bare repository keeps source .lfsconfig settings out of uploads.
    staging = repo.parent / "lfs-upload.git"
    git("init", "--bare", str(staging))
    git("remote", "add", "backup", BACKUP_SSH, cwd=staging)
    batch, staged_bytes = [], 0
    for entry in needed:
        if batch and (staged_bytes + entry[1] > MAX_STAGED_BYTES or len(batch) == BATCH_SIZE):
            upload_batch(staging, batch)
            batch, staged_bytes = [], 0
        batch.append(entry)
        staged_bytes += entry[1]
    if batch:
        upload_batch(staging, batch)


def sync(repo):
    backup_refs = remote_refs(BACKUP_SSH)
    live_source = remote_refs(SOURCE)
    tips = retained_tips()
    audit = os.environ.get("AUDIT_LFS") == "true"
    if not live_source:
        raise BackupError("Source has no accessible branches or tags")
    refs_match = all(backup_refs.get(ref) == oid for ref, oid in live_source.items())
    known_tips = set(backup_refs.values())
    if not audit and refs_match and all(oid in known_tips for _, oid in tips):
        print("All source refs and event tips are already on backup.")
        return

    git("clone", "--bare", SOURCE, str(repo))
    git("remote", "add", "backup", BACKUP_SSH, cwd=repo)
    refs = git("for-each-ref", "--format=%(objectname)%09%(refname)", "refs/heads", "refs/tags", cwd=repo).stdout
    source_refs = {ref: oid for oid, ref in (line.split("\t", 1) for line in refs.splitlines())}
    compared_refs = set(source_refs) | {ref for ref, _ in tips}
    fetch_missing_tips(repo, "backup", (
        backup_refs[ref] for ref in compared_refs
        if ref.startswith("refs/heads/") and ref in backup_refs and backup_refs[ref] != source_refs.get(ref)
    ))
    updates = plan_updates(repo, source_refs, backup_refs)
    for ref, oid in tips:
        retain_push_tip(repo, ref, oid, source_refs, backup_refs, updates)
    if updates or audit:
        sync_lfs(repo)
    if not updates:
        print("No Git ref updates required.")
        return

    git("push", "--atomic", "--porcelain", "backup", *(f"{oid}:{ref}" for ref, oid in updates.items()),
        cwd=repo, capture=False)
    verified = remote_refs(BACKUP_SSH)
    if any(verified.get(ref) != oid for ref, oid in updates.items()):
        raise BackupError("A destination Git ref did not match after push")
    print(f"Verified {len(updates)} updated Git refs on the backup.")


def main():
    if os.environ.get("GITHUB_REPOSITORY_ID") != SOURCE_ID:
        raise BackupError("This sync is enabled only for the verified source repository")
    private_key = os.environ.pop("AARIS_BACKUP_DEPLOY_KEY", "")
    if not private_key.strip():
        raise BackupError("The backup deploy key is missing from Actions secrets")
    os.environ["GIT_TERMINAL_PROMPT"] = "0"
    os.environ["GIT_CONFIG_NOSYSTEM"] = "1"
    os.environ["GIT_CONFIG_GLOBAL"] = os.devnull
    with tempfile.TemporaryDirectory(prefix="aaris-backup-") as root:
        workspace = Path(root)
        identity = workspace / "deploy_key"
        identity.touch(mode=0o600)
        identity.write_text(private_key.strip() + "\n")
        del private_key
        known_hosts = workspace / "known_hosts"
        known_hosts.write_text(GITHUB_HOST_KEY + "\n")
        os.environ["GIT_SSH_COMMAND"] = shlex.join([
            "ssh", "-F", os.devnull, "-i", str(identity), "-o", "BatchMode=yes",
            "-o", "IdentitiesOnly=yes", "-o", "StrictHostKeyChecking=yes",
            "-o", f"UserKnownHostsFile={known_hosts}", "-o", "ConnectTimeout=15",
        ])
        sync(workspace / "repo.git")


if __name__ == "__main__":
    try:
        main()
    except BackupError as error:
        sys.exit(f"Backup sync failed: {error}")
