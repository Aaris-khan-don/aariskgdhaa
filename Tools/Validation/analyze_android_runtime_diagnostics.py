#!/usr/bin/env python3
"""Summarize AarisDiagnostics JSONL without echoing device IDs or raw logs.

Offline source evidence, not a diagnosis of Android ANRs, LMKs or GPU faults.
"""
import argparse
from collections import Counter, deque
import json
import math
from pathlib import Path
import sys

MAX_LINE_CHARS = 262144
MAX_EVENTS = 500000
KNOWN_REASONS = {
    "start", "startup", "frame-stall", "sample", "low-memory",
    "asset-unload-complete", "pause", "quit", "terrain-render-audit",
    "previous-process-exit"
}
# Stable Android 11+ ApplicationExitInfo getReason() values. Treat SIGNALED
# as ambiguous: some devices report low-memory kills this way.
# Names are sanitized classifications, not device logs or proof of a driver bug.
EXIT_REASON_LABELS = {
    2: "signaled",
    3: "low-memory-kill",
    4: "java-crash",
    5: "native-crash",
    6: "anr",
}
LIMITATIONS = (
    "Statistics summarize Unity's emitted records, not full frame traces, "
    "Android PSS, native crash logs or a proof of causation. Repeated rolling "
    "frame maxima can refer to the same hitch. Views partition frames. "
    "Activities overlap and must not be summed. Timing comparisons on legacy "
    "records may lack the render thread and paired votes. Absence of a signal does not "
    "rule out an ANR, LMK or graphics-driver failure."
)


def number(record, key, *, minimum=0.0):
    value = record.get(key)
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    try:
        value = float(value)
    except OverflowError:
        return None
    if not math.isfinite(value) or value < minimum:
        return None
    return round(value, 3)


def pacing(row, interval):
    """Show the whole interval beside its end-of-window display settings."""
    requested = number(row, "targetFps", minimum=1)
    effective = number(row, "effectiveTargetFps", minimum=1)
    frames = number(interval, "frames", minimum=1)
    seconds = number(interval, "seconds", minimum=.001)
    samples = number(row, "cpuOnlyTimingSamples", minimum=1)
    rate = frames / seconds if frames and seconds else None
    return {
        "requestedFpsAtEnd": requested,
        "effectiveFpsAtEnd": effective,
        "targetMsAtEnd": round(1000 / effective, 3) if effective else None,
        "intervalFps": round(rate, 3) if rate is not None and math.isfinite(rate) else None,
        "peakFixedStepsPerRender": number(row, "peakFixedStepsPerRender"),
        "lastCpuOnlyMs": number(row, "latestCpuOnlyFrameMs", minimum=.001) if samples else None,
    }


# Position in the list is the bit in AarisMobileStreamingFrameGate.
# Decode only known bits. Never accept display text from an input record.
ACTIVITY = ("Turn", "Shot", "Scope", "Physics", "AssetCleanup", "SceneIntegration",
            "Input", "Hit", "Kill", "Loot", "BotWake", "Drop")
WORK = ("General", "SceneLoad", "SceneUnload", "VisualIn", "VisualOut", "ShaderDraw",
        "RivalRig", "RivalProxy", "RivalReceiver", "Index", "RoadVehicle", "GroundLoot",
        "GroundSupply", "LeafPool", "VehicleRetirement", "FlightVisual", "LootRetirement")


def slow_frames(window):
    """Return None for legacy or inconsistent records, including partial counters."""
    keys = ("slowActivityOnly", "slowStreamingOnly", "slowBoth", "slowUnmarked")
    fields = keys + ("frames", "slowestFrameInInterval", "slowestActivityMask",
                     "slowestStreamingMask")
    if any(type(window.get(key)) is not int or window[key] < 0 for key in fields):
        return None
    total = sum(window[key] for key in keys)
    frame = window["slowestFrameInInterval"]
    activity = window["slowestActivityMask"]
    work = window["slowestStreamingMask"]
    if (max(total, frame) > window["frames"] or bool(total) != bool(frame) or
            activity >= 1 << len(ACTIVITY) or work >= 1 << len(WORK)):
        return None
    if total:
        group = "slowBoth" if activity and work else "slowActivityOnly" if activity else (
            "slowStreamingOnly" if work else "slowUnmarked")
        if not window[group]:
            return None
    elif activity or work:
        return None
    return {
        "atLeast50Ms": total,
        **{key: window[key] for key in keys},
        "slowestFrameInInterval": frame or None,
        "slowestActivity": [label for bit, label in enumerate(ACTIVITY) if activity & (1 << bit)],
        "slowestStreaming": [label for bit, label in enumerate(WORK) if work & (1 << bit)],
    }


VIEWS = ("loadingOrUnknown", "plane", "freefall", "canopy", "ground")
ACTIVITIES = ("turn", "loot", "botWake", "shot")


def frame_groups(window, names):
    """Keep the runtime's disjoint views separate from overlapping actions."""
    total = window["frames"]
    if type(total) is not int or total <= 0:
        return None
    groups = {}
    for name in names:
        raw = window.get(name)
        if not isinstance(raw, dict):
            return None
        counts = {k: raw.get(k) for k in
                  ("frames", "atLeast50Ms", "atLeast100Ms", "slowWithStreaming")}
        peak = number(raw, "maxMs")
        if peak is None or any(type(n) is not int or n < 0 for n in counts.values()):
            return None
        if not (max(counts["atLeast100Ms"], counts["slowWithStreaming"]) <=
                counts["atLeast50Ms"] <= counts["frames"] <= total):
            return None
        if not counts["frames"] and peak:
            return None
        groups[name] = dict(counts, maxMs=peak)
    if names == VIEWS and sum(g["frames"] for g in groups.values()) != total:
        return None
    return groups


def timing_dominance(row):
    """A conservative window signal, never a per-frame attribution."""
    samples = row.get("gpuTimingSamples")
    if type(samples) is not int or samples < 5:
        return None
    gpu = number(row, "meanGpuFrameMs")
    main = number(row, "meanCpuMainMs")
    # Legacy reports omitted render time. Zero is also a valid single-thread
    # backend reading. A present but corrupt timer must not imply zero work.
    render = number(row, "meanCpuRenderMs") if "meanCpuRenderMs" in row else 0
    if None in (main, render, gpu) or not 0 < gpu < 180:
        return None
    cpu = max(main, render)
    if not 0 < cpu < 180:
        return None
    if cpu >= 16.7 and cpu > gpu * 1.35:
        dominant = "cpu"
    elif gpu >= 16.7 and gpu > cpu * 1.35:
        dominant = "gpu"
    else:
        return None

    # Max of thread means can hide alternating main/render stalls. When
    # available require agreement with the runtime's paired per-frame votes.
    if "cpuLimitedSamples" in row or "gpuLimitedSamples" in row:
        cpu_votes, gpu_votes = row.get("cpuLimitedSamples"), row.get("gpuLimitedSamples")
        if (type(cpu_votes) is not int or type(gpu_votes) is not int or
                min(cpu_votes, gpu_votes) < 0 or cpu_votes + gpu_votes > samples):
            return None
        agree, other = (cpu_votes, gpu_votes) if dominant == "cpu" else (gpu_votes, cpu_votes)
        if agree < 3 or agree < 2 * other:
            return None
    return dominant


def analyze(lines):
    reasons = Counter()
    # Keep the latest half hour at the normal 15-second cadence. Export
    # numeric fields explicitly so device names and raw logs stay private.
    intervals = deque(maxlen=120)
    interval_count = 0
    invalid = valid = oversized = 0
    truncated = False
    max_frame = max_p95 = None
    max_unload_ms = None
    max_plane_resolve = max_plane_instantiate = max_plane_total = None
    active_unload_stall_records = 0
    cpu_limited_windows = gpu_limited_windows = 0
    plane_high_detail = None
    previous_exit_reason_codes = set()
    started = completed = suppressed = 0
    optional_constrained = None
    optional_counters = {
        "optionalStreamImportDeferrals": None,
        "optionalStreamImportSettleDeferrals": None,
        "optionalStreamPressureDeferredFrames": None,
    }

    def maximum(old, new):
        return old if new is None else new if old is None else max(old, new)

    for index, line in enumerate(lines):
        if index >= MAX_EVENTS:
            truncated = True
            break
        if len(line) > MAX_LINE_CHARS:
            oversized += 1
            continue
        try:
            row = json.loads(line)
        except (ValueError, TypeError, RecursionError):
            invalid += 1
            continue
        if not isinstance(row, dict):
            invalid += 1
            continue
        valid += 1
        if isinstance(row.get("optionalStreamConstrained"), bool):
            optional_constrained = row["optionalStreamConstrained"]
        for key in optional_counters:
            optional_counters[key] = maximum(optional_counters[key], number(row, key))
        reason = row.get("reason")
        reason = reason if isinstance(reason, str) and reason in KNOWN_REASONS else "other"
        reasons[reason] += 1
        interval = row.get("interval")
        if (reason == "sample" and isinstance(interval, dict) and
                (number(interval, "frames") or 0) > 0):
            interval_count += 1
            trend = {key: number(interval, key) for key in (
                "frames", "seconds", "p50Ms", "p95Ms", "p99Ms", "maxMs", "collections",
                "over50Ms", "over100Ms", "atLeastOneSecond")}
            trend["endUnscaledSeconds"] = number(row, "seconds")
            trend["slowFrames"] = slow_frames(interval)
            trend["views"] = frame_groups(interval, VIEWS)
            trend["activities"] = frame_groups(interval, ACTIVITIES)
            trend["pacing"] = pacing(row, interval)
            for key in ("managedBytes", "unityAllocatedBytes", "androidThermalStatus",
                        "androidForecastThermalHeadroom", "gpuTimingSamples"):
                trend[key] = number(row, key)
            if trend["gpuTimingSamples"]:
                trend["meanGpuFrameMs"] = number(row, "meanGpuFrameMs")
                trend["meanCpuMainMs"] = number(row, "meanCpuMainMs")
                trend["meanCpuRenderMs"] = number(row, "meanCpuRenderMs")
            intervals.append(trend)
        max_frame = maximum(max_frame, number(row, "maxFrameMs"))
        max_p95 = maximum(max_p95, number(row, "p95FrameMs"))
        max_unload_ms = maximum(max_unload_ms, number(row, "lastAssetUnloadElapsedMs"))
        max_plane_resolve = maximum(max_plane_resolve, number(row, "planeModelResolveMs"))
        max_plane_instantiate = maximum(max_plane_instantiate,
                                        number(row, "planeInstantiateMs"))
        max_plane_total = maximum(max_plane_total, number(row, "planeTotalCreationMs"))
        if number(row, "planeModelResolveMs") is not None and isinstance(
                row.get("planeHighDetailSelected"), bool):
            plane_high_detail = row["planeHighDetailSelected"]
        if reason == "frame-stall" and row.get("assetUnloadInProgress") is True:
            active_unload_stall_records += 1
        started = max(started, int(number(row, "assetUnloadStartedCount") or 0))
        completed = max(completed, int(number(row, "assetUnloadCompletedCount") or 0))
        suppressed = max(suppressed, int(number(row, "assetUnloadSuppressedCount") or 0))
        if reason == "sample":
            dominant = timing_dominance(row)
            if dominant == "cpu":
                cpu_limited_windows += 1
            elif dominant == "gpu":
                gpu_limited_windows += 1
        code = number(row, "previousExitReasonCode")
        if code is not None and code <= 1000:
            previous_exit_reason_codes.add(int(code))

    signals = []
    if reasons["frame-stall"]:
        signals.append("Unity emitted explicit long-frame records; inspect matching frame timings")
    if reasons["low-memory"]:
        signals.append("Unity received low-memory notifications; check Android LMK/PSS evidence")
    if active_unload_stall_records:
        signals.append(
            "Some long-frame records overlap an in-flight asset unload; association is not causation"
        )
    if max_plane_total is not None and max_plane_total >= 100:
        signals.append(
            "Aircraft creation wall time reached >=100 ms; compare resolve, instantiate and setup"
        )
    if cpu_limited_windows:
        signals.append(
            "At least one sampled window was CPU-time dominant (main or render); Unity profiler required"
        )
    if gpu_limited_windows:
        signals.append(
            "At least one sampled window was GPU-time dominant; Android GPU profiler required"
        )
    if 3 in previous_exit_reason_codes:
        signals.append(
            "Android exit history reports a previous low-memory kill; compare PSS "
            "and memory-pressure evidence")
    if 6 in previous_exit_reason_codes:
        signals.append(
            "Android exit history reports a previous ANR; inspect ANR and "
            "main-thread traces before assigning its cause")
    if 5 in previous_exit_reason_codes:
        signals.append(
            "Android exit history reports a previous native crash; inspect the "
            "native tombstone before inferring a graphics-driver fault")
    if 4 in previous_exit_reason_codes:
        signals.append(
            "Android exit history reports a previous Java crash; inspect the "
            "redacted exception trace")
    if 2 in previous_exit_reason_codes:
        signals.append(
            "Android exit history reports a signal; some Android devices report "
            "low-memory kills as SIGNALED, so this reason alone is ambiguous")
    if not valid:
        signals.append("No valid Aaris JSON telemetry was provided")
    return {
        "valid_records": valid,
        "invalid_records": invalid,
        "oversized_records_skipped": oversized,
        "input_truncated_at_record_limit": truncated,
        "event_counts": dict(sorted(reasons.items())),
        "intervals": {
            "samples": interval_count,
            "older_samples_omitted": interval_count - len(intervals),
            "percentile_bin_ms": 0.25,
            "percentile_overflow_ms": 1000,
            "recent": list(intervals),
        },
        "frame_windows": {
            "explicit_stall_reports": reasons["frame-stall"],
            "max_recorded_rolling_frame_ms": max_frame,
            "max_recorded_p95_ms": max_p95,
            "cpu_dominant_sample_windows": cpu_limited_windows,
            "gpu_dominant_sample_windows": gpu_limited_windows
        },
        "memory_recovery": {
            "low_memory_reports": reasons["low-memory"],
            "asset_unloads_started_cumulative_max": started,
            "asset_unloads_completed_cumulative_max": completed,
            "asset_unloads_suppressed_cumulative_max": suppressed,
            "max_reported_unload_wall_ms": max_unload_ms,
            "stall_records_during_asset_unload": active_unload_stall_records
        },
        "aircraft_startup": {
            "model_resolve_ms_max": max_plane_resolve,
            "prefab_instantiate_ms_max": max_plane_instantiate,
            "total_visual_create_ms_max": max_plane_total,
            "high_detail_selected_when_observed": plane_high_detail
        },
        "optional_streaming": {
            "constrained_policy_when_observed": optional_constrained,
            "import_busy_attempts_cumulative_max": optional_counters["optionalStreamImportDeferrals"],
            "integration_frame_attempts_cumulative_max": optional_counters["optionalStreamImportSettleDeferrals"],
            "pressure_recovery_frames_cumulative_max": optional_counters["optionalStreamPressureDeferredFrames"],
        },
        "previous_process_exit_reason_codes_observed": sorted(previous_exit_reason_codes),
        "previous_process_exit_reason_labels_observed": [
            EXIT_REASON_LABELS.get(code, "other")
            for code in sorted(previous_exit_reason_codes)
        ],
        "signals_to_investigate": signals,
        "limitations": LIMITATIONS
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", help="AarisDiagnostics/current.jsonl, or - for stdin")
    parser.add_argument("--output", help="Optional sanitized JSON output destination")
    args = parser.parse_args(argv)
    if args.input == "-":
        result = analyze(sys.stdin)
    else:
        with open(args.input, "r", encoding="utf-8", errors="replace") as source:
            result = analyze(source)
    result_json = json.dumps(result, sort_keys=True, indent=2) + "\n"
    if args.output:
        Path(args.output).write_text(result_json, encoding="utf-8")
    else:
        sys.stdout.write(result_json)


if __name__ == "__main__":
    main()
