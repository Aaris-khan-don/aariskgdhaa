#!/usr/bin/env python3
"""Run real Unity tactical acceptance and Android shader checks on an exact /tmp project.

The caller exports the intended repository revision into /tmp first. This tool
does not checkout, stash, reset, copy over the live project, or build a player.
Every log, imported Unity cache and evidence file stays under /tmp.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import signal
import subprocess
import time


UNITY_VERSION = "6000.3.26f1"
DEFAULT_EDITOR = Path("/workspaces/Unity-Game-Aris/.git/aaris-runtime/editors") / UNITY_VERSION / "Editor/Unity"
GATES = {
    "tactical": ("Aaris.MapReview.Editor.AarisTacticalSystemsAcceptanceQA.Run", "acceptance-evidence.json"),
    "shader": ("Aaris.MapReview.Editor.AarisTacticalSystemsShaderQA.Run", "shader-evidence.json"),
    "presentation": ("Aaris.MapReview.Editor.AarisTacticalSystemsAcceptanceQA.Run", "acceptance-evidence.json"),
}


def under_tmp(value: str) -> Path:
    path = Path(value).resolve()
    if path == Path("/tmp") or not path.is_relative_to("/tmp"):
        raise ValueError("The project and evidence directories must be distinct directories below /tmp.")
    return path


def native_sources(project: Path) -> dict[str, str]:
    selected = []
    for path in (project / "Assets").rglob("*"):
        if path.is_file() and path.suffix in {".cs", ".shader", ".cginc", ".hlsl", ".asmdef", ".asmref", ".rsp", ".json", ".unity"}:
            selected.append(path)
    selected.extend(path for path in (project / "ProjectSettings").glob("*") if path.is_file())
    selected.extend(project / "Packages" / name for name in ("manifest.json", "packages-lock.json")
                    if (project / "Packages" / name).is_file())
    return {str(path.relative_to(project)): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in sorted(selected)}


def refuse_existing_editor() -> None:
    for entry in Path("/proc").iterdir():
        if not entry.name.isdigit():
            continue
        try:
            argv = (entry / "cmdline").read_bytes().split(b"\0")
        except (FileNotFoundError, PermissionError, ProcessLookupError):
            continue
        if argv and argv[0].endswith(b"/Editor/Unity") and b"-projectPath" in argv:
            raise RuntimeError("A Unity project session is already active; do not start a concurrent Editor.")


def save(path: Path, value: object) -> None:
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def stop_owned_editor(process: subprocess.Popen) -> None:
    """Unity can create another process group; retain exact descendants first."""
    snapshot = {}
    for entry in Path("/proc").iterdir():
        if not entry.name.isdigit():
            continue
        try:
            fields = (entry / "stat").read_text().rsplit(")", 1)[1].split()
            snapshot[int(entry.name)] = (int(fields[1]), fields[19])
        except (FileNotFoundError, PermissionError, ProcessLookupError, ValueError, IndexError):
            continue
    owned = {process.pid}
    while True:
        children = {pid for pid, (parent, _) in snapshot.items() if parent in owned}
        if children <= owned:
            break
        owned.update(children)

    def still_same(pid: int) -> bool:
        try:
            fields = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()
            return pid in snapshot and fields[19] == snapshot[pid][1]
        except (FileNotFoundError, PermissionError, ProcessLookupError, IndexError):
            return False

    for sig in (signal.SIGTERM, signal.SIGKILL):
        for pid in sorted(owned, reverse=True):
            if still_same(pid):
                try:
                    os.kill(pid, sig)
                except ProcessLookupError:
                    pass
        try:
            process.wait(timeout=8)
        except subprocess.TimeoutExpired:
            pass
        if sig == signal.SIGTERM:
            # A reaped xvfb wrapper does not prove its Unity child exited.
            deadline = time.monotonic() + 5
            while any(still_same(pid) for pid in owned) and time.monotonic() < deadline:
                time.sleep(.1)


def check_report(path: Path, gate: str, revision: str, started: float) -> dict:
    if not path.is_file() or path.stat().st_mtime < started - 1:
        raise RuntimeError(f"{gate}: missing or stale native evidence")
    report = json.loads(path.read_text(encoding="utf-8"))
    if report.get("result") != "PASS" or report.get("unity") != UNITY_VERSION:
        raise RuntimeError(f"{gate}: native evidence did not pass with the required Unity version")
    if report.get("sourceCommit") != revision:
        raise RuntimeError(f"{gate}: report revision does not match the reviewed candidate")
    if gate == "shader":
        programs = report.get("programs", [])
        if not programs or not all(item.get("passed") and item.get("payloadBytes", 0) > 0 for item in programs):
            raise RuntimeError("shader: failed or empty compiled program")
        if {item.get("platform") for item in programs} != {"GLES3x", "Vulkan"}:
            raise RuntimeError("shader: both required Android compilers were not exercised")
    elif gate == "presentation":
        check_presentation_report(path.parent, report, revision, started)
    else:
        if report.get("presentationOnly"):
            raise RuntimeError("tactical: a presentation-only report cannot satisfy simulation/performance acceptance")
        if report.get("completedRestarts", 0) < 2 or report.get("matchesObserved", 0) < 3:
            raise RuntimeError("tactical: three actual scene matches were not observed")
        if not report.get("cases") or not all(item.get("passed") for item in report["cases"]):
            raise RuntimeError("tactical: native behavioral cases are missing or failed")
        for field in ("frameMs", "mainThreadMs", "directorTickMs", "soundTickMs", "gcBytesPerFrame"):
            metric = report.get(field, {})
            if metric.get("samples", 0) <= 0:
                raise RuntimeError(f"tactical: unavailable measured metric: {field}")
            for key in ("mean", "p95", "p99", "maximum"):
                value = metric.get(key)
                if not isinstance(value, (float, int)) or not math.isfinite(value) or value < 0:
                    raise RuntimeError(f"tactical: invalid measured metric: {field}/{key}")
    return report


PRESENTATION_PNGS = {
    "boarding-aircraft-isolated.png", "freefall-isolated.png", "parachute-isolated.png",
    "tactical-sound-and-damage-hud.png", "supply-aircraft-isolated.png", "supply-parachute-isolated.png",
    "supply-smoke-near-isolated.png", "supply-smoke-400m-isolated.png", "grenade-trajectory-preview.png",
    "gloo-placement-preview.png", "gloo-blocked-preview-isolated.png", "gloo-deployed-isolated.png",
    "victory-result.png", "elimination-result.png",
}


def check_presentation_report(folder: Path, report: dict, revision: str, started: float) -> None:
    if not report.get("presentationOnly") or not report.get("actualPlayMode") or report.get("graphicsAPI") == "Null":
        raise RuntimeError("presentation: actual isolated native graphics were not observed")
    if (report.get("screenWidth"), report.get("screenHeight"), report.get("matchesObserved"),
            report.get("completedRestarts")) != (1280, 720, 2, 1):
        raise RuntimeError("presentation: required landscape/two-results/real-restart contract missing")
    if report.get("measuredFrames", 0) != 0 or report.get("stressRivalHealthFixtures", 0) != 0:
        raise RuntimeError("presentation: visual evidence must not masquerade as a stress/performance sample")
    for field in ("frameMs", "mainThreadMs", "directorTickMs", "soundTickMs", "gcBytesPerFrame", "publishTickMs"):
        if (report.get(field) or {}).get("samples", 0) != 0:
            raise RuntimeError("presentation: unexpected measured performance distribution")
    if any((folder / name).exists() for name in ("frame-samples.csv", "marker-samples.csv")):
        raise RuntimeError("presentation: separate graphics run unexpectedly produced timing samples")
    if not report.get("cases") or not all(item.get("passed") for item in report["cases"]):
        raise RuntimeError("presentation: missing or failed native behavioral checks")
    if set(report.get("screenshots", [])) != PRESENTATION_PNGS:
        raise RuntimeError("presentation: required native photographs/screenshots are incomplete")
    for name in PRESENTATION_PNGS:
        image = folder / name
        if not image.is_file() or image.stat().st_mtime < started - 1:
            raise RuntimeError("presentation: missing or stale PNG: " + name)
        content = image.read_bytes()
        if len(content) <= 1024 or content[:8] != b"\x89PNG\r\n\x1a\n" or content[12:16] != b"IHDR" or \
                tuple(int.from_bytes(content[a:a + 4], "big") for a in (16, 20)) != (1280, 720) or \
                content[-12:] != b"\x00\x00\x00\x00IEND\xaeB`\x82":
            raise RuntimeError("presentation: invalid or incomplete 1280x720 native PNG: " + name)
    photo_path = folder / "presentation-photos.json"
    restoration_path = folder / "presentation-isolation.json"
    for evidence in (photo_path, restoration_path):
        if not evidence.is_file() or evidence.stat().st_mtime < started - 1:
            raise RuntimeError("presentation: missing or stale auxiliary native evidence")
    photos = json.loads(photo_path.read_text())
    restore = json.loads(restoration_path.read_text())
    if photos.get("result") != "PASS" or photos.get("unity") != UNITY_VERSION or photos.get("sourceCommit") != revision:
        raise RuntimeError("presentation: camera readback evidence did not pass on this source")
    entries = photos.get("photos", [])
    if len(entries) != 4 or {item.get("file") for item in entries} != {
            "supply-aircraft-isolated.png", "supply-parachute-isolated.png", "supply-smoke-near-isolated.png", "supply-smoke-400m-isolated.png"}:
        raise RuntimeError("presentation: all four actual supply photographs are required")
    for item in entries:
        distant = item.get("file") == "supply-smoke-400m-isolated.png"
        if (item.get("width"), item.get("height")) != (1280, 720) or item.get("nativeFrame", 0) <= 0 or \
                item.get("foregroundPixels", 0) <= (32 if distant else 100) or item.get("magentaPixels", 1000000) >= 4608 or \
                distant and abs(item.get("distanceToBoundsCenter", 0) - 400) > .01:
            raise RuntimeError("presentation: camera photograph lacks valid native foreground/distance evidence")
    if restore.get("unity") != UNITY_VERSION or restore.get("sourceCommit") != revision or restore.get("failure") or \
            not restore.get("runtimeRestoreCompleted") or not restore.get("editRestoreCompleted") or \
            restore.get("allowedMask") != 536871168 or restore.get("qaVisualLayer") != 29 or \
            restore.get("savedSceneCameras") != restore.get("restoredSceneCameras", 0) + restore.get("unloadedOriginalSceneCameras", 0) or \
            restore.get("rendererLayerOverrides") != restore.get("rendererLayersRestored", 0) + restore.get("destroyedVisualObjects", 0):
        raise RuntimeError("presentation: camera/layer restoration was not fully verified")


def check_native_startup_progress(folder: Path) -> bool:
    """Returns false once simulation leaves boot; never watches profile phases."""
    progress, readiness = folder / "progress.txt", folder / "readiness.txt"
    if not progress.exists() and not readiness.exists():
        return True
    text = progress.read_text(encoding="utf-8") if progress.exists() else ""
    phases = re.findall(r"phase=([a-z_]+)", text)
    phase = phases[-1] if phases else "world_boot"
    if phase not in {"preplay_setup", "preplay_scene", "preplay_enter", "world_boot"}:
        return False
    latest = max(path.stat().st_mtime for path in (progress, readiness) if path.exists())
    quiet = time.time() - latest
    if quiet < 120:
        return True
    detail = {"result": "FAIL", "reason": "Native pre-Play/world startup heartbeat did not advance for 120 wall-clock seconds",
              "phase": phase, "secondsWithoutProgress": quiet,
              "lastReadiness": readiness.read_text(encoding="utf-8")[-4000:] if readiness.exists() else "unavailable",
              "progress": text[-4000:]}
    try:
        detail["nativeThreads"] = subprocess.run(
            ["ps", "-L", "-C", "Unity", "-o", "pid,tid,stat,pcpu,time,comm,wchan:24"],
            capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.TimeoutExpired) as error:
        detail["diagnosticError"] = str(error)
    save(folder / "startup-watchdog.json", detail)
    raise TimeoutError("tactical: native pre-Play/world startup stalled for 120 seconds; see startup-watchdog.json")


def run_gate(gate: str, args: argparse.Namespace, project: Path, evidence: Path) -> dict:
    entry, report_name = GATES[gate]
    folder = evidence / gate
    folder.mkdir()
    env = os.environ.copy()
    (folder / "tmp").mkdir()
    env.update(TMPDIR=str(folder / "tmp"), TMP=str(folder / "tmp"), TEMP=str(folder / "tmp"))
    env["AARIS_TACTICAL_QA_COMMIT"] = args.revision
    env["AARIS_TACTICAL_QA_DIR"] = str(folder)
    env["AARIS_TACTICAL_SHADER_QA_DIR"] = str(folder)
    env["AARIS_TACTICAL_QA_SAMPLE_SECONDS"] = str(args.sample_seconds)
    env["AARIS_TACTICAL_QA_RENDERING"] = "isolated" if gate == "presentation" else args.graphics_mode if gate == "tactical" else "rendered"
    cache = project / "Library" / "AarisNativeHostCache"
    for name in ("mesa-shader-cache", "xdg-cache", "gi-cache"):
        (cache / name).mkdir(parents=True, exist_ok=True)
    env["MESA_SHADER_CACHE_DIR"] = str(cache / "mesa-shader-cache")
    env["XDG_CACHE_HOME"] = str(cache / "xdg-cache")
    command = ["xvfb-run", "-a", "-s", "-screen 0 1280x720x24", str(args.editor),
               "-batchmode", "-giCustomCacheLocation", str(cache / "gi-cache"),
               "-upmLogFile", str(folder / "upm.log"),
               "-projectPath", str(project), "-executeMethod", entry,
               "-logFile", str(folder / "unity.log")]
    if gate == "tactical" and args.graphics_mode == "headless":
        command.append("-nographics")
    started = time.time()
    print(f"AARIS_TACTICAL_NATIVE_{gate}=running", flush=True)
    with (folder / "stdout.log").open("w", encoding="utf-8") as output:
        process = subprocess.Popen(command, env=env, stdout=output, stderr=subprocess.STDOUT,
                                   start_new_session=True)
        try:
            watch_startup = gate in {"tactical", "presentation"}
            while True:
                try:
                    code = process.wait(timeout=30)
                    break
                except subprocess.TimeoutExpired:
                    elapsed = time.time() - started
                    print(f"AARIS_TACTICAL_NATIVE_{gate}_ELAPSED_SECONDS={int(elapsed)}", flush=True)
                    if watch_startup:
                        watch_startup = check_native_startup_progress(folder)
                    if elapsed >= args.timeout:
                        raise TimeoutError(f"{gate}: Editor exceeded the bounded deadline")
        except BaseException:
            stop_owned_editor(process)
            raise
    if code != 0:
        raise RuntimeError(f"{gate}: Unity exited with {code}; inspect {folder / 'unity.log'}")
    report = check_report(folder / report_name, gate, args.revision, started)
    print(f"AARIS_TACTICAL_NATIVE_{gate}=PASS", flush=True)
    return {"gate": gate, "result": "PASS", "elapsedSeconds": time.time() - started,
            "evidence": str(folder / report_name),
            "casesOrPrograms": len(report.get("cases", report.get("programs", [])))}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", required=True)
    parser.add_argument("--evidence", required=True, help="New, unique directory below /tmp")
    parser.add_argument("--revision", required=True)
    parser.add_argument("--editor", type=Path, default=DEFAULT_EDITOR)
    parser.add_argument("--gates", nargs="+", choices=tuple(GATES), default=list(GATES))
    parser.add_argument("--sample-seconds", type=float, default=45.0)
    parser.add_argument("--graphics-mode", choices=("rendered", "headless"), default="headless",
                        help="Headless runs genuine native simulation but explicitly excludes rendered UI/GPU evidence")
    parser.add_argument("--timeout", type=int, default=1200)
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9a-f]{40}", args.revision):
        parser.error("--revision requires the full reviewed source commit")
    if not 15 <= args.sample_seconds <= 120 or not 60 <= args.timeout <= 1800:
        parser.error("Use 15–120 sample seconds and a 60–1800 second gate timeout")
    project, evidence = under_tmp(args.project), under_tmp(args.evidence)
    if evidence == project or evidence.is_relative_to(project) or project.is_relative_to(evidence):
        parser.error("Project and retained evidence directories must not contain one another")
    if (project / ".git").exists():
        parser.error("Use a source export under /tmp, never a git worktree or checkout")
    if not args.editor.is_file() or not os.access(args.editor, os.X_OK):
        parser.error("The actual persistent Unity Editor is unavailable")
    version = (project / "ProjectSettings/ProjectVersion.txt").read_text(encoding="utf-8")
    if f"m_EditorVersion: {UNITY_VERSION}\n" not in version:
        parser.error("Candidate project does not target the requested exact Unity version")
    for entry, _ in (GATES[name] for name in args.gates):
        if not (project / "Assets/AarisWorld/Editor" / (entry.split(".")[-2] + ".cs")).is_file():
            parser.error("Candidate is missing its native QA source")
    refuse_existing_editor()
    evidence.mkdir(parents=True, exist_ok=False)
    before = native_sources(project)
    save(evidence / "source-manifest.json", before)
    summary = {"result": "RUNNING", "sourceCommit": args.revision, "unity": UNITY_VERSION,
               "project": str(project), "cpuCount": os.cpu_count(), "gates": [],
               "androidPlayerBuilt": False, "androidDeviceTested": False}
    summary["tacticalGraphicsMode"] = args.graphics_mode
    summary["presentationGraphicsMode"] = "isolated" if "presentation" in args.gates else "not requested"
    summary["temporaryCacheRoot"] = str(project / "Library" / "AarisNativeHostCache")
    code = 1
    try:
        for gate in args.gates:
            summary["gates"].append(run_gate(gate, args, project, evidence))
        summary["result"] = "PASS"
        code = 0
    except Exception as error:
        summary["result"] = "FAIL"
        summary["error"] = f"{type(error).__name__}: {error}"
        print(summary["error"], flush=True)
    finally:
        try:
            after = native_sources(project)
            save(evidence / "source-after.json", after)
            summary["candidateSourceUnchanged"] = before == after
            if before != after:
                summary["changedCandidateSources"] = sorted(name for name in set(before) | set(after) if before.get(name) != after.get(name))
                summary["result"] = "FAIL"
                summary["error"] = summary.get("error", "") + " Native source/settings/data changed during execution."
                code = 1
        except Exception as hash_error:
            summary["result"] = "FAIL"
            summary["error"] = summary.get("error", "") + " Candidate hash check failed: " + str(hash_error)
            code = 1
        save(evidence / "summary.json", summary)
    print("AARIS_TACTICAL_NATIVE_RESULT=" + summary["result"], flush=True)
    return code


if __name__ == "__main__":
    raise SystemExit(main())
