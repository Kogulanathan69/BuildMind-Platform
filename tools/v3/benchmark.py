"""Reproducible V3 benchmark scenarios (WP11).

Measures wall-clock and peak memory for the scenarios the directive names, using the same synthetic fixtures as the
test suite. Every number printed was measured on this machine in this run: nothing is extrapolated, and no capacity
or production throughput is claimed from it. Run:

    python tools/v3/benchmark.py [--repeats 3] [--json out.json]
"""
import argparse
import json
import os
import statistics
import sys
import time
import tracemalloc

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "python-services"))

from app.drawings.package import build  # noqa: E402
from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3  # noqa: E402
from tests.v3.test_architecture_v3 import HOUSE, TWO_STOREY_COURT  # noqa: E402
from tests.v3.test_generation_v3 import PROGRAMME, payload  # noqa: E402

RECT = [(0, 0), (12, 0), (12, 18), (0, 18)]
IRREGULAR = [(0, 0), (22, 0), (26, 9), (19, 21), (4, 24), (0, 14)]
NARROW = [(0, 0), (7.5, 0), (7.5, 34), (0, 34)]
WIDE = [(0, 0), (30, 0), (30, 34), (0, 34)]
# The same programmes the test suite uses, so a benchmark run and a test run exercise the same work.
COMPACT = PROGRAMME          # six rooms, single storey
SINGLE = HOUSE               # nine rooms, single storey
MULTI = TWO_STOREY_COURT     # two storeys with a stair on each level

SCENARIOS = [
    ("small rectangular land", dict(parcel=RECT, programme=COMPACT, floors=1)),
    ("irregular parcel", dict(parcel=IRREGULAR, roles=("FRONT", "SIDE", "SIDE", "REAR", "REAR", "SIDE"),
                              programme=SINGLE, floors=1)),
    ("narrow parcel, compact programme", dict(parcel=NARROW, programme=COMPACT, floors=1)),
    ("narrow parcel, full programme", dict(parcel=NARROW, programme=SINGLE, floors=1)),
    ("multi-storey L-shaped house", dict(parcel=WIDE, programme=MULTI, floors=2,
                                         requirements=dict(style="L_SHAPED", storeys=2))),
    ("multi-storey courtyard house", dict(parcel=WIDE, programme=MULTI, floors=2,
                                          requirements=dict(style="COURTYARD", storeys=2))),
    ("multi-storey U-shaped house", dict(parcel=WIDE, programme=MULTI, floors=2,
                                         requirements=dict(style="U_SHAPED", storeys=2))),
]


def requirements_document(style: str, storeys: int) -> dict:
    """The same shape the V3 requirements contract accepts in the test fixtures."""
    return {"schemaVersion": "bm-requirements/3.0", "storeys": storeys, "style": style}


def one_run(case: dict) -> dict:
    options = {k: v for k, v in case.items() if k != "requirements"}
    body = payload(**options)
    if "requirements" in case:
        body["requirements"] = requirements_document(**case["requirements"])
    request = GenerationRunRequestV3.model_validate_json(json.dumps(body))
    tracemalloc.start()
    started = time.perf_counter()
    result = run_generation_v3(request)
    elapsed = (time.perf_counter() - started) * 1000
    _, peak = tracemalloc.get_traced_memory()
    tracemalloc.stop()
    alternatives = result["v3"]["alternatives"]
    drawing_ms = None
    if alternatives:
        geometry = alternatives[0]["geometryV3"]
        started = time.perf_counter()
        build(geometry, project_name="benchmark", date="2026-12-03")
        drawing_ms = (time.perf_counter() - started) * 1000
    return {
        "status": result["v3"]["status"],
        "reasonCode": result["v3"]["reasonCode"],
        "alternatives": len(alternatives),
        "generationMs": round(elapsed, 2),
        "drawingPackageMs": None if drawing_ms is None else round(drawing_ms, 2),
        "peakMemoryMiB": round(peak / 1024 / 1024, 2),
        "stages": result["v3"]["timings"]["stages"],
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--json")
    args = parser.parse_args()

    report = {"measuredAtUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
              "python": sys.version.split()[0], "repeats": args.repeats,
              "note": "Measured on the machine that ran this script with synthetic fixtures. Not a capacity or "
                      "production-throughput estimate. drawingPackageMs is one complete A1 + A3 + DXF + SVG "
                      "package for the first alternative; the multi-storey rows are the large-package case.",
              "scenarios": []}
    for name, case in SCENARIOS:
        runs = [one_run(case) for _ in range(args.repeats)]
        times = [r["generationMs"] for r in runs]
        drawing = [r["drawingPackageMs"] for r in runs if r["drawingPackageMs"] is not None]
        entry = {
            "scenario": name,
            "status": runs[-1]["status"],
            "reasonCode": runs[-1]["reasonCode"],
            "alternatives": runs[-1]["alternatives"],
            "generationMs": {"min": round(min(times), 2), "median": round(statistics.median(times), 2),
                             "max": round(max(times), 2)},
            "drawingPackageMs": ({"min": round(min(drawing), 2), "median": round(statistics.median(drawing), 2),
                                  "max": round(max(drawing), 2)} if drawing else None),
            "peakMemoryMiB": max(r["peakMemoryMiB"] for r in runs),
            "stages": runs[-1]["stages"],
        }
        report["scenarios"].append(entry)
        drawn = entry["drawingPackageMs"]["median"] if entry["drawingPackageMs"] else "—"
        print(f"{name:34s} {entry['status']:14s} alts={entry['alternatives']} "
              f"gen={entry['generationMs']['median']:8.2f} ms  drawings={drawn} ms  peak={entry['peakMemoryMiB']} MiB")
    if args.json:
        with open(args.json, "w") as handle:
            json.dump(report, handle, indent=2)
        print(f"\nwritten: {args.json}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
