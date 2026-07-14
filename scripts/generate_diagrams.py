#!/usr/bin/env python3
"""Extract Mermaid diagrams from ACADEMIC_PROJECT_REPORT.md and render PNG/SVG."""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
REPORT = ROOT / "ACADEMIC_PROJECT_REPORT.md"
DIAGRAMS_DIR = ROOT / "docs" / "diagrams"

FIGURE_TITLES = {
    1: "dual-layer-system-architecture",
    2: "software-module-dependency",
    3: "end-to-end-application-workflow",
    4: "yolo-inference-pipeline",
    5: "arcore-depth-processing-pipeline",
    6: "unified-scene-graph-construction",
    7: "navigation-decision-engine-flow",
    8: "safe-corridor-planner",
    9: "global-navigation-route-fusion",
    10: "voice-input-output-pipeline",
    11: "free-maps-stack",
    12: "evaluation-dashboard-data-flow",
    13: "android-deployment-architecture",
    14: "use-case-diagram",
    15: "sequence-voice-initiated-navigation",
    16: "class-diagram-core-managers",
    17: "activity-ar-navigation-session",
    18: "component-diagram",
    19: "state-route-risk-guidance",
}


def extract_mermaid_blocks(text: str) -> list[str]:
    return re.findall(r"```mermaid\s*\n(.*?)```", text, flags=re.DOTALL)


def main() -> int:
    if not REPORT.is_file():
        print(f"Report not found: {REPORT}", file=sys.stderr)
        return 1

    text = REPORT.read_text(encoding="utf-8")
    blocks = extract_mermaid_blocks(text)
    if len(blocks) != 19:
        print(f"Expected 19 Mermaid blocks, found {len(blocks)}", file=sys.stderr)
        return 1

    DIAGRAMS_DIR.mkdir(parents=True, exist_ok=True)
    mmd_files: list[Path] = []

    for i, block in enumerate(blocks, start=1):
        slug = FIGURE_TITLES.get(i, f"figure-{i:02d}")
        mmd_path = DIAGRAMS_DIR / f"figure-{i:02d}-{slug}.mmd"
        mmd_path.write_text(block.strip() + "\n", encoding="utf-8")
        mmd_files.append(mmd_path)
        print(f"Wrote {mmd_path.name}")

    config_path = DIAGRAMS_DIR / "mermaid-config.json"
    config_path.write_text(
        '{\n'
        '  "theme": "default",\n'
        '  "flowchart": { "useMaxWidth": true, "htmlLabels": true },\n'
        '  "sequence": { "useMaxWidth": true }\n'
        '}\n',
        encoding="utf-8",
    )

    failed: list[str] = []
    for mmd_path in mmd_files:
        png_path = mmd_path.with_suffix(".png")
        svg_path = mmd_path.with_suffix(".svg")
        for fmt, out_path in (("png", png_path), ("svg", svg_path)):
            npx = "npx.cmd" if sys.platform == "win32" else "npx"
            cmd = [
                npx,
                "--yes",
                "@mermaid-js/mermaid-cli@11.4.0",
                "-i",
                str(mmd_path),
                "-o",
                str(out_path),
                "-c",
                str(config_path),
                "-b",
                "white",
                "-w",
                "1920",
                "-H",
                "1080",
                "--scale",
                "2",
            ]
            print(f"Rendering {out_path.name}...")
            result = subprocess.run(cmd, cwd=ROOT, capture_output=True, text=True)
            if result.returncode != 0:
                print(result.stderr or result.stdout, file=sys.stderr)
                failed.append(out_path.name)

    if failed:
        print(f"Failed renders: {', '.join(failed)}", file=sys.stderr)
        return 1

    print(f"\nGenerated {len(mmd_files)} diagrams in {DIAGRAMS_DIR}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
