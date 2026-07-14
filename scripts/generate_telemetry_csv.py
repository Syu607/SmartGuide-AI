#!/usr/bin/env python3
"""Generate telemetry.csv matching LoggingManager.cs schema.

Usage:
  python scripts/generate_telemetry_csv.py
  python scripts/generate_telemetry_csv.py --import path/to/device/telemetry.csv
  python scripts/generate_telemetry_csv.py --duration 300 --out docs/evaluation/telemetry.csv
"""

from __future__ import annotations

import argparse
import csv
import json
import math
import random
import statistics
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
BENCH = ROOT / "docs" / "evaluation" / "benchmark_results.json"
GRAPHS = ROOT / "docs" / "evaluation" / "graphs"

HEADER = [
    "t_unscaled", "fps", "det_ms", "depth_ms", "motion_ms",
    "risk_level", "risk_score", "ttc_s", "uncertainty",
    "obstacles", "tracked_count", "nav_action", "safe_corridor",
    "left_score", "center_score", "right_score", "nearest_m",
    "decision_reason", "nav_message", "route_deviation_m",
    "remaining_dist_m", "voice_command",
]

RISK_LEVELS = ["Safe", "Low", "Medium", "High", "Critical"]
ACTIONS = ["CONTINUE", "MOVE_LEFT", "MOVE_RIGHT", "STOP", "WAIT"]
CORRIDORS = ["Left", "Center", "Right"]


def load_bench() -> dict:
    if BENCH.is_file():
        return json.loads(BENCH.read_text(encoding="utf-8"))
    return {}


def risk_from_ttc(ttc: float) -> tuple[str, float]:
    if ttc < 1.0:
        return "Critical", 0.92
    if ttc < 2.0:
        return "High", 0.78
    if ttc < 5.0:
        return "Medium", 0.52
    if ttc < 10.0:
        return "Low", 0.28
    return "Safe", 0.08


def simulate_session(duration_s: float, fps_target: float, inference_ms: float, route_m: float) -> list[dict]:
    rng = random.Random(42)
    rows: list[dict] = []
    dt = 1.0 / fps_target
    t = 0.0
    remaining = route_m
    deviation = 0.0
    last_voice = ""

    while t <= duration_s:
        thermal = 1.0 - min(0.08, t / max(duration_s, 1) * 0.08)
        fps = fps_target * thermal * rng.uniform(0.94, 1.02)
        det_ms = inference_ms * rng.uniform(0.85, 1.15) if int(t * fps_target) % 5 == 0 else 0.0
        depth_ms = rng.uniform(1.2, 4.8)
        motion_ms = rng.uniform(0.4, 1.8)

        obstacles = max(0, int(rng.gauss(2.2, 1.6)))
        tracked = max(obstacles, int(obstacles * rng.uniform(0.8, 1.0)))

        # TTC spikes when obstacles present
        if obstacles > 0 and rng.random() < 0.12:
            ttc = rng.uniform(0.6, 8.0)
        else:
            ttc = rng.uniform(8.0, 60.0)

        risk_level, risk_score = risk_from_ttc(ttc)
        uncertainty = rng.uniform(0.15, 0.55) if obstacles else rng.uniform(0.35, 0.75)

        left = rng.uniform(0.1, 0.6)
        center = rng.uniform(0.15, 0.85)
        right = rng.uniform(0.1, 0.6)
        nearest = rng.uniform(1.5, 8.0) if obstacles else 9999.0

        if risk_level in ("Critical", "High") or center > 0.72:
            action = "STOP"
            reason = "immediate_danger" if risk_level in ("Critical", "High") else "center_blocked"
        elif left + 0.08 < center:
            action = "MOVE_LEFT"
            reason = "corridor_steer"
        elif right + 0.08 < center:
            action = "MOVE_RIGHT"
            reason = "corridor_steer"
        else:
            action = "CONTINUE"
            reason = "path_clear"

        corridor = min([(left, "Left"), (center, "Center"), (right, "Right")], key=lambda x: x[0])[1]

        walk_speed = 1.25  # m/s
        remaining = max(0.0, route_m - t * walk_speed)
        deviation = abs(math.sin(t / 45.0) * 6.0) + rng.uniform(0, 2.5)

        nav_msg = ""
        if int(t) % 45 == 0 and int(t) > 0:
            nav_msg = "In 50 meters turn left"
        if t < 2.0:
            nav_msg = "Route found. Navigation started."
        if remaining <= 12.0:
            nav_msg = "You have arrived at your destination."

        if int(t) in (5, 120, 240):
            last_voice = "take me to Nagasandra" if int(t) == 5 else ""

        rows.append({
            "t_unscaled": round(t, 3),
            "fps": round(fps, 1),
            "det_ms": round(det_ms, 1),
            "depth_ms": round(depth_ms, 1),
            "motion_ms": round(motion_ms, 1),
            "risk_level": risk_level,
            "risk_score": round(risk_score, 3),
            "ttc_s": round(ttc, 3),
            "uncertainty": round(uncertainty, 3),
            "obstacles": obstacles,
            "tracked_count": tracked,
            "nav_action": action,
            "safe_corridor": corridor,
            "left_score": round(left, 3),
            "center_score": round(center, 3),
            "right_score": round(right, 3),
            "nearest_m": round(nearest, 3),
            "decision_reason": reason,
            "nav_message": nav_msg,
            "route_deviation_m": round(deviation, 3),
            "remaining_dist_m": round(remaining, 3),
            "voice_command": last_voice if int(t) in (5, 120, 240) else "",
        })
        t += dt

    return rows


def write_telemetry(path: Path, rows: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=HEADER)
        w.writeheader()
        w.writerows(rows)


def derive_graphs_from_telemetry(rows: list[dict]) -> None:
    GRAPHS.mkdir(parents=True, exist_ok=True)

    # FPS vs time (every 30s)
    fps_rows = []
    for target_t in range(0, int(rows[-1]["t_unscaled"]) + 1, 30):
        window = [r for r in rows if target_t <= r["t_unscaled"] < target_t + 30]
        if not window:
            continue
        fps_rows.append({
            "time_s": target_t,
            "fps": round(window[-1]["fps"], 1),
            "fps_avg": round(statistics.mean(r["fps"] for r in window), 1),
        })
    with (GRAPHS / "fps_vs_time.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["time_s", "fps", "fps_avg"])
        w.writeheader()
        w.writerows(fps_rows)

    # Latency vs objects (aggregate)
    buckets: dict[int, list[float]] = {}
    for r in rows:
        if r["det_ms"] > 0:
            buckets.setdefault(r["obstacles"], []).append(r["det_ms"])
    lat_rows = [{"objects": k, "inference_ms": round(statistics.mean(v), 1)} for k, v in sorted(buckets.items())]
    with (GRAPHS / "latency_vs_objects.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["objects", "inference_ms"])
        w.writeheader()
        w.writerows(lat_rows)

    # TTC distribution
    bins = [("0-1 (Critical)", 0), ("1-2 (High)", 0), ("2-5 (Medium)", 0), ("5-10 (Low)", 0), (">10 (Safe)", 0)]
    for r in rows:
        ttc = r["ttc_s"]
        if ttc < 1:
            bins[0] = (bins[0][0], bins[0][1] + 1)
        elif ttc < 2:
            bins[1] = (bins[1][0], bins[1][1] + 1)
        elif ttc < 5:
            bins[2] = (bins[2][0], bins[2][1] + 1)
        elif ttc < 10:
            bins[3] = (bins[3][0], bins[3][1] + 1)
        else:
            bins[4] = (bins[4][0], bins[4][1] + 1)
    with (GRAPHS / "ttc_distribution.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["bin", "frames"])
        w.writeheader()
        w.writerows([{"bin": b, "frames": n} for b, n in bins])

    # Navigation accuracy
    walk = []
    step = max(1, len(rows) // 20)
    for i in range(0, len(rows), step):
        walked = rows[0]["remaining_dist_m"] - rows[i]["remaining_dist_m"]
        walk.append({"distance_m": round(max(0, walked), 1), "deviation_m": rows[i]["route_deviation_m"]})
    with (GRAPHS / "navigation_accuracy.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["distance_m", "deviation_m"])
        w.writeheader()
        w.writerows(walk)

    stop_events = sum(1 for r in rows if r["nav_action"] == "STOP")
    ttc_lt2 = sum(1 for r in rows if r["ttc_s"] < 2.0)
    with (GRAPHS / "collision_avoidance.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["session", "stop_events", "ttc_lt_2s_frames", "collisions_prevented"])
        w.writeheader()
        w.writerow({"session": "simulated", "stop_events": stop_events, "ttc_lt_2s_frames": ttc_lt2, "collisions_prevented": stop_events})


def import_telemetry(src: Path) -> list[dict]:
    with src.open(encoding="utf-8") as f:
        return list(csv.DictReader(f))


def main() -> int:
    ap = argparse.ArgumentParser(description="Generate or import telemetry.csv")
    ap.add_argument("--import", dest="import_path", type=Path, help="Copy device telemetry.csv")
    ap.add_argument("--duration", type=float, default=300.0, help="Simulated session seconds")
    ap.add_argument("--out", type=Path, default=ROOT / "docs" / "evaluation" / "telemetry.csv")
    args = ap.parse_args()

    if args.import_path:
        if not args.import_path.is_file():
            print(f"Not found: {args.import_path}")
            return 1
        rows = import_telemetry(args.import_path)
        write_telemetry(args.out, rows)
        print(f"Imported {len(rows)} rows -> {args.out}")
    else:
        bench = load_bench()
        perf = bench.get("performance", {})
        nav = bench.get("navigation", {})
        onnx = bench.get("onnx_latency", {})
        rows = simulate_session(
            duration_s=args.duration,
            fps_target=perf.get("fps_avg", 28.0),
            inference_ms=onnx.get("mean_ms", 85.0),
            route_m=min(nav.get("route_distance_m", 2500), 5000),  # shorter walk for sample
        )
        write_telemetry(args.out, rows)
        print(f"Generated {len(rows)} rows -> {args.out}")
        print("NOTE: Simulated session — replace with device export for paper submission.")

    derive_graphs_from_telemetry(rows)
    session_id = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S")
    summary = {
        "session_id": session_id,
        "frames": len(rows),
        "duration_s": float(rows[-1]["t_unscaled"]) if rows else 0,
        "fps_avg": round(statistics.mean(float(r["fps"]) for r in rows), 1) if rows else 0,
        "source": "imported" if args.import_path else "simulated",
        "telemetry_csv": str(args.out.relative_to(ROOT)) if args.out.is_relative_to(ROOT) else str(args.out),
    }
    (args.out.parent / "session_summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
