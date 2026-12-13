"""Verify committed map assets, their hydrated bytes, and every required LFS cache object.

This read-only check uses the historical MapBuild asset scope. It does not fetch,
checkout, repair, or author assets. Ordinary Git assets remain ordinary Git assets.
"""

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import subprocess
import tempfile


WORLD = "Assets/AarisWorld"
TERRAIN = "Assets/TerrainDemoScene_URP/Terrain/Data"
CHUNK_BYTES = 1024 * 1024
POINTER_LIMIT = 1024
POINTER = re.compile(
    rb"version https://git-lfs.github.com/spec/v1\n"
    rb"oid sha256:([0-9a-f]{64})\nsize (0|[1-9][0-9]*)\n"
)


class VerificationError(RuntimeError):
    pass


def git(root, *args, data=None, env=None):
    command = ["git", "--no-replace-objects", "-C", str(root), *args]
    env = dict(os.environ if env is None else env, GIT_NO_LAZY_FETCH="1")
    result = subprocess.run(command, input=data, stdout=subprocess.PIPE,
                            stderr=subprocess.PIPE, timeout=60, env=env)
    if result.returncode:
        detail = result.stderr.decode("utf-8", "replace").strip()[-2000:]
        raise VerificationError("Git command failed: " + " ".join(args[:3]) + ": " + detail)
    return result.stdout


def in_scope(relative):
    path = PurePosixPath(relative)
    return (
        (relative.startswith(WORLD + "/") and path.suffix in (".asset", ".png"))
        or (str(path.parent) == TERRAIN and path.suffix == ".asset")
    )


def tree_entries(root, revision):
    result = {}
    for record in git(root, "ls-tree", "-rzl", "--full-tree", revision).split(b"\0"):
        if not record:
            continue
        metadata, name = record.split(b"\t", 1)
        mode, kind, oid, size = metadata.decode("ascii").split()
        relative = os.fsdecode(name)
        if relative.startswith("/") or any(p in ("", ".", "..") for p in relative.split("/")):
            raise VerificationError("Invalid committed path: " + repr(relative))
        result[relative] = (mode, kind, oid, int(size) if size != "-" else None)
    return result


def regular_file(path, anchor):
    """Reject leaf and ancestor symlinks before opening a payload or cache object."""
    try:
        relative = path.relative_to(anchor)
        current = anchor
        if not stat.S_ISDIR(current.lstat().st_mode):
            raise VerificationError("Not a regular directory: " + str(current))
        for component in relative.parts[:-1]:
            current /= component
            if not stat.S_ISDIR(current.lstat().st_mode):
                raise VerificationError("Not a regular directory: " + str(current))
        info = path.lstat()
    except (FileNotFoundError, NotADirectoryError) as exc:
        raise VerificationError("Missing file or parent: " + str(path)) from exc
    if not stat.S_ISREG(info.st_mode):
        raise VerificationError("Not a regular file: " + str(path))
    return info


def file_identity(info):
    return (info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns)


def fingerprint(path, anchor):
    before = regular_file(path, anchor)
    digest = hashlib.sha256()
    size = 0
    prefix = b""
    with path.open("rb") as stream:
        opened = os.fstat(stream.fileno())
        if (opened.st_dev, opened.st_ino) != (before.st_dev, before.st_ino):
            raise VerificationError("File changed while opening: " + str(path))
        while True:
            block = stream.read(CHUNK_BYTES)
            if not block:
                break
            if len(prefix) < POINTER_LIMIT:
                prefix += block[:POINTER_LIMIT - len(prefix)]
            digest.update(block)
            size += len(block)
        after = os.fstat(stream.fileno())
    final = regular_file(path, anchor)
    if (file_identity(before) != file_identity(after)
            or file_identity(after) != file_identity(final) or size != final.st_size):
        raise VerificationError("File changed during verification: " + str(path))
    return size, digest.hexdigest(), prefix


def pointer_like(prefix):
    # Detect canonical pointers and pointer-shaped damaged headers, including a
    # missing version line. This scope contains native assets, not LFS tutorials.
    return (b"git-lfs.github.com/spec/" in prefix
            or prefix.startswith(b"oid sha256:"))


def compare_ordinary_blob(root, relative, oid, expected_size):
    """Compare raw HEAD bytes directly with the working file, using bounded RAM."""
    path = root / relative
    before = regular_file(path, root)
    command = ["git", "--no-replace-objects", "-C", str(root), "cat-file", "blob", oid]
    env = dict(os.environ, GIT_NO_LAZY_FETCH="1")
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env)
    try:
        seen = 0
        prefix = b""
        with path.open("rb") as stream:
            opened = os.fstat(stream.fileno())
            if (opened.st_dev, opened.st_ino) != (before.st_dev, before.st_ino):
                raise VerificationError("File changed while opening: " + str(path))
            while True:
                block = process.stdout.read(CHUNK_BYTES)
                if not block:
                    break
                if len(prefix) < POINTER_LIMIT:
                    prefix += block[:POINTER_LIMIT - len(prefix)]
                if stream.read(len(block)) != block:
                    raise VerificationError("Ordinary Git bytes differ from HEAD blob: " + relative)
                seen += len(block)
            if stream.read(1) or seen != expected_size:
                raise VerificationError("Ordinary Git bytes differ from HEAD blob: " + relative)
            after = os.fstat(stream.fileno())
        final = regular_file(path, root)
        if file_identity(before) != file_identity(after) or file_identity(after) != file_identity(final):
            raise VerificationError("File changed during verification: " + str(path))
        detail = process.stderr.read().decode("utf-8", "replace")[-2000:]
        if process.wait(timeout=60):
            raise VerificationError("Reading committed Git blob failed: " + relative + ": " + detail)
        if pointer_like(prefix):
            raise VerificationError("Ordinary Git asset contains a committed LFS pointer: " + relative)
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
        process.stdout.close()
        process.stderr.close()


def attributes(root, paths, env=None):
    raw = git(root, "check-attr", "-z", "--stdin", "filter",
              data=b"\0".join(os.fsencode(p) for p in paths) + b"\0", env=env)
    fields = raw.split(b"\0")
    if fields[-1:] != [b""] or len(fields) != 3 * len(paths) + 1:
        raise VerificationError("Malformed git check-attr response")
    result = {}
    for index, expected in enumerate(paths):
        name, key, value = fields[index * 3:index * 3 + 3]
        if os.fsdecode(name) != expected or key != b"filter":
            raise VerificationError("Unexpected git check-attr response")
        result[expected] = os.fsdecode(value)
    return result


def head_attributes(root, entries, paths):
    """Let Git parse exact committed attributes without local/global overrides.

    A private empty repository contains only the committed .gitattributes files.
    No git worktree command, checkout, asset copy, or source-index write is used.
    This also supports Git versions predating check-attr --source.
    """
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_ATTR_NOSYSTEM="1")
    with tempfile.TemporaryDirectory(prefix="aaris-lfs-attributes-", dir="/tmp") as temporary:
        isolated = Path(temporary)
        git(isolated, "-c", "init.templateDir=", "init", "--quiet", env=env)
        git(isolated, "config", "core.attributesFile", os.devnull, env=env)
        for relative, (mode, kind, oid, size) in entries.items():
            if PurePosixPath(relative).name != ".gitattributes":
                continue
            if mode not in ("100644", "100755") or kind != "blob":
                raise VerificationError("Committed attributes are not a regular blob: " + relative)
            if size > 4 * CHUNK_BYTES:
                raise VerificationError("Oversized committed attribute file: " + relative)
            payload = git(root, "cat-file", "blob", oid)
            destination = isolated / relative
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_bytes(payload)
        return attributes(isolated, paths, env=env)


def present_scope_paths(root):
    result = set()
    world = root / WORLD
    if world.exists():
        for directory, directories, filenames in os.walk(world, followlinks=False):
            for name in directories + filenames:
                path = Path(directory) / name
                relative = path.relative_to(root).as_posix()
                if in_scope(relative):
                    result.add(relative)
    terrain = root / TERRAIN
    if terrain.exists():
        for path in terrain.iterdir():
            if path.suffix == ".asset":
                result.add(path.relative_to(root).as_posix())
    return result


def cache_directory(root):
    # Git LFS resolves lfs.storage and linked git-directory layouts itself. This
    # command only reads configuration; no endpoint/network operation is invoked.
    lines = git(root, "lfs", "env").splitlines()
    values = [os.fsdecode(line.split(b"=", 1)[1]) for line in lines
              if line.startswith(b"LocalMediaDir=")]
    if len(values) != 1 or not Path(values[0]).is_absolute():
        raise VerificationError("git lfs env did not provide one absolute LocalMediaDir")
    return Path(values[0])


def verify(root):
    root = Path(root).resolve()
    top = Path(os.fsdecode(git(root, "rev-parse", "--show-toplevel")).strip()).resolve()
    if root != top:
        raise VerificationError("Run from the repository root: " + str(top))
    revision = git(root, "rev-parse", "--verify", "HEAD").decode("ascii").strip()
    entries = tree_entries(root, revision)
    paths = sorted(relative for relative in entries if in_scope(relative))
    if not paths:
        raise VerificationError("No committed assets in the historical MapBuild verification scope")
    extras = present_scope_paths(root) - set(paths)
    if extras:
        raise VerificationError("Uncommitted asset in verification scope: " + sorted(extras)[0])
    committed_filters = head_attributes(root, entries, paths)
    working_filters = attributes(root, paths)
    for relative in paths:
        if committed_filters[relative] != working_filters[relative]:
            raise VerificationError("Working attributes differ from HEAD for " + relative)
    cache = cache_directory(root) if "lfs" in committed_filters.values() else None
    verified_cache = {}
    lfs_count = ordinary_count = lfs_bytes = ordinary_bytes = 0
    for relative in paths:
        mode, kind, oid, blob_size = entries[relative]
        if mode not in ("100644", "100755") or kind != "blob":
            raise VerificationError("Committed asset is not a regular blob: " + relative)
        size, sha256, prefix = fingerprint(root / relative, root)
        if pointer_like(prefix):
            raise VerificationError("Working asset is an LFS pointer, not hydrated native bytes: " + relative)
        if committed_filters[relative] == "lfs":
            committed = git(root, "cat-file", "blob", oid) if blob_size <= POINTER_LIMIT else b""
            match = POINTER.fullmatch(committed)
            if match is None:
                raise VerificationError("Malformed committed LFS pointer: " + relative)
            expected_oid, expected_size = match[1].decode("ascii"), int(match[2])
            if (size, sha256) != (expected_size, expected_oid):
                raise VerificationError("Hydrated LFS bytes differ from HEAD pointer: " + relative)
            if expected_oid not in verified_cache:
                cached = cache / expected_oid[:2] / expected_oid[2:4] / expected_oid
                cache_size, cache_sha, cache_prefix = fingerprint(cached, cache)
                if pointer_like(cache_prefix) or (cache_size, cache_sha) != (expected_size, expected_oid):
                    raise VerificationError("LFS cache bytes differ from HEAD pointer: " + relative)
                verified_cache[expected_oid] = expected_size
            elif verified_cache[expected_oid] != expected_size:
                raise VerificationError("Contradictory sizes for one LFS content OID: " + relative)
            lfs_count += 1
            lfs_bytes += size
        else:
            if blob_size != size:
                raise VerificationError("Ordinary Git bytes differ from HEAD blob: " + relative)
            compare_ordinary_blob(root, relative, oid, blob_size)
            ordinary_count += 1
            ordinary_bytes += size
    if git(root, "rev-parse", "--verify", "HEAD").decode("ascii").strip() != revision:
        raise VerificationError("HEAD changed during verification")
    return {
        "schema_version": 2,
        "status": "passed",
        "head": revision,
        "verified_tracked_paths": len(paths),
        "verified_new_lfs_objects": lfs_count,
        "legacy_count_semantics": "LFS-backed paths, not distinct OIDs; ordinary Git paths are counted separately",
        "verified_distinct_lfs_objects": len(verified_cache),
        "verified_ordinary_git_paths": ordinary_count,
        "verified_lfs_payload_bytes": lfs_bytes,
        "verified_lfs_cache_bytes": sum(verified_cache.values()),
        "verified_ordinary_git_bytes": ordinary_bytes,
        "attribute_source": "Committed HEAD .gitattributes; effective working filters must agree",
        "scope": [WORLD + "/**/*.asset", WORLD + "/**/*.png", TERRAIN + "/*.asset"],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path.cwd())
    args = parser.parse_args()
    try:
        result = verify(args.root)
    except (VerificationError, OSError, subprocess.TimeoutExpired) as exc:
        print(json.dumps({"status": "failed", "error": str(exc)}, sort_keys=True))
        return 1
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
