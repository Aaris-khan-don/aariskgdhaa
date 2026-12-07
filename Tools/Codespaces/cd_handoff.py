"""Portable CD checkpoints. Only project facts are copied to a selected host."""
import base64
import hashlib
import json
import re

from main_repository import DEFAULT_MAIN

STATE_BRANCH = "state/cd-handoff"
LIMIT = 768 * 1024


def project_key(target):
    return str(target.repository_id) + "-" + hashlib.sha256(target.branch.encode()).hexdigest()


def github_file(controller, filename, revision):
    path = f"repos/{DEFAULT_MAIN.repository}/contents/{filename}?ref={revision}"
    item = controller.gh_json(["api", path], controller.master(), transport_limit=35)
    if (not isinstance(item, dict) or item.get("type") != "file" or item.get("path") != filename
            or item.get("encoding") != "base64" or not isinstance(item.get("content"), str)
            or type(item.get("size")) is not int or not 0 < item["size"] <= LIMIT):
        raise ValueError("invalid GitHub file")
    data = base64.b64decode("".join(item["content"].split()), validate=True)
    blob = hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()
    if len(data) != item["size"] or blob != item.get("sha"):
        raise ValueError("invalid GitHub blob")
    return data.decode("utf-8")


def snapshot(controller, target, checkpoint, provider_error):
    versions = {}
    for branch in ("main", STATE_BRANCH):
        ref = controller.gh_json(["api", f"repos/{DEFAULT_MAIN.repository}/git/ref/heads/{branch}"],
                                 controller.master(), transport_limit=30)
        obj = ref.get("object") if isinstance(ref, dict) else None
        if (not isinstance(obj, dict) or ref.get("ref") != "refs/heads/" + branch or obj.get("type") != "commit"
                or not re.fullmatch("[0-9a-f]{40}", str(obj.get("sha")))):
            raise ValueError("invalid handoff revision")
        versions[branch] = obj["sha"]
    path = "HANDOFF.md" if target == DEFAULT_MAIN else "projects/" + project_key(target) + "/HANDOFF.md"
    checkpoint = {**checkpoint, "target": target.receipt(), "document_revisions": versions}
    try:
        notes = github_file(controller, path, versions[STATE_BRANCH])
    except provider_error as exc:
        if target == DEFAULT_MAIN or exc.http != 404:
            raise
        notes = ""
    return {"AGENTS.md": github_file(controller, "AGENTS.md", versions["main"]),
            "HANDOFF.md": notes,
            "checkpoint.json": json.dumps(checkpoint, sort_keys=True, ensure_ascii=False) + "\n"}


# Sent from the immutable installed release. Documents arrive on stdin as data.
# Identical retries reuse one snapshot. The visible 'current' link switches only
# after all documents are present. No tracked project files are touched.
RECEIVER = r"""
import hashlib, json, os, shutil, stat, sys, tempfile
from pathlib import Path
raw = sys.stdin.buffer.read(2*1024*1024+1)
if len(raw) > 2*1024*1024: raise ValueError("size")
files = json.loads(raw)
if set(files) != {"AGENTS.md","HANDOFF.md","checkpoint.json"}: raise ValueError("files")
if any(not isinstance(v,str) for v in files.values()): raise ValueError("data")
digest = hashlib.sha256(raw).hexdigest()
os.umask(0o077)
root = Path.home()/".aaris-handoff"
root.mkdir(mode=0o700, exist_ok=True)
st = root.lstat()
if not stat.S_ISDIR(st.st_mode) or st.st_uid != os.getuid() or st.st_mode & 0o077: raise ValueError("owner")
dest = root/digest
temp = Path(tempfile.mkdtemp(dir=root))
try:
    stage = temp/"snapshot"
    stage.mkdir()
    for name, content in files.items():
        (stage/name).write_bytes(content.encode())
    if not os.path.lexists(dest):
        os.rename(stage,dest)
    if not stat.S_ISDIR(dest.lstat().st_mode): raise ValueError("snapshot")
    for name, content in files.items():
        p = dest/name
        if not stat.S_ISREG(p.lstat().st_mode) or p.stat().st_size != len(content.encode()) or p.read_bytes()!=content.encode():
            raise ValueError("content")
    (temp/"current").symlink_to(digest)
    os.replace(temp/"current",root/"current")
finally:
    shutil.rmtree(temp)
print(digest)
"""
