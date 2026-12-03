"""Small, read-only probe used inside the existing Codespace discovery SSH request."""
import hashlib
import os
from pathlib import Path
import re


def container_facts(project, release=Path("/etc/os-release"),
                    log=Path("/workspaces/.codespaces/.persistedshare/creation.log")):
    fields = {}
    for line in release.read_text().splitlines():
        key, _, value = line.partition("=")
        if key in ("ID", "VERSION_ID"):
            fields[key] = value.strip().strip("\"'")
    if fields == {"ID": "ubuntu", "VERSION_ID": "22.04"}:
        return {"kind": "ubuntu"}
    if fields.get("ID") != "alpine":
        return {"kind": "unsupported"}
    try:
        with log.open("rb") as source:
            source.seek(max(0, os.fstat(source.fileno()).st_size - 262144))
            tail = source.read(262144)
    except OSError:
        return {"kind": "unsupported"}
    starts = re.findall(rb"(?m)^([^\r\n]{0,80})Creating recovery container\b", tail)
    if not starts:
        return {"kind": "unsupported"}
    result = {"kind": "recovery", "episode": hashlib.sha256(starts[-1]).hexdigest()}
    for key, relative in (("config", ".devcontainer/minimal-ubuntu/devcontainer.json"),
                          ("startup", "Tools/Turbo/ensure_agent.sh")):
        path = project / relative
        if path.resolve() != path or not path.is_file() or path.stat().st_size > 65536:
            continue
        contents = path.read_bytes()
        result[key] = hashlib.sha1(b"blob " + str(len(contents)).encode() + b"\0" + contents).hexdigest()
    return result
