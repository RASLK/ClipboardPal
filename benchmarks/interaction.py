"""Check the headless panel and capture p95 targets from one set of synthetic measurements."""

import argparse
import csv
import math
from collections import defaultdict
from pathlib import Path

CAPTURE_COLUMNS = ["pair", "mode", "width", "height", "construction_ms", "source_ms", "host_ms", "frame_ms"]


def milliseconds(value):
    """Reject missing, negative and non-finite times instead of recording a false pass."""
    number = float(value)
    if not math.isfinite(number) or number < 0:
        raise ValueError
    return number


def measured_frames(rows, expected, *, displays=None):
    """Require one observation of every expected operation and use nearest-rank percentiles."""
    groups = defaultdict(list)
    if not rows.fieldnames or len(set(rows.fieldnames)) != len(rows.fieldnames):
        raise ValueError
    for row in rows:
        if None in row or None in row.values():
            raise ValueError
        mode = row["mode" if displays is not None else "operation"]
        key = (int(row["pair"]), int(row.get("turn", 0)), mode)
        expected.remove(key)
        frame = milliseconds(row["frame_ms"])
        if displays is not None:
            size = int(row["width"]), int(row["height"])
            displays.add(size)
            if min(size) <= 0 or len(displays) > 1:
                raise ValueError
            host = milliseconds(row["host_ms"])
            if max(milliseconds(row["construction_ms"]), milliseconds(row["source_ms"])) > host or host > frame:
                raise ValueError
            if "selection_ms" in row:
                milliseconds(row["selection_ms"])
        elif milliseconds(row["results_ms"]) > frame:
            raise ValueError
        groups[mode].append(frame)
    if expected:
        raise ValueError
    for name in sorted(groups):
        values = sorted(groups[name])
        yield name, len(values), values[math.ceil(0.95 * len(values)) - 1], 100


def search_keys():
    """Match the alternating query forms and input routes in PanelSearchTimingSeparatesInputAndRendering."""
    for pair in range(100):
        for turn in range(4):
            prefix = "routed_" if (pair + turn // 2) % 2 else ""
            query = "last_character" if (pair + turn) % 2 else "whole_query"
            for operation in (query, "clear", "reenter"):
                yield pair, turn, prefix + operation


def measurements(cycles, search, capture):
    """Read the endurance summary and the per-frame records without loading any clipboard data."""
    with (cycles / "panel-endurance.csv").open(newline="", encoding="utf-8") as stream:
        samples = csv.reader(stream)
        if next(samples) != ["cycles", "managed_bytes_after_gc", "working_set_bytes", "os_handles"]:
            raise ValueError
        for checkpoint in range(0, 10_001, 1_000):
            index, managed, resident, handles = map(int, next(samples))
            if index != checkpoint or min(managed, resident) <= 0 or handles < 0:
                raise ValueError
        if next(samples) != ["operation", "count", "p50_ms", "p95_ms", "max_ms"]:
            raise ValueError
        for operation, count, limit in (("open", 10_000, 50), ("search", 100, 100)):
            name, size, median, p95, peak = next(samples)
            if name != operation or int(size) != count:
                raise ValueError
            if not milliseconds(median) <= milliseconds(p95) <= milliseconds(peak):
                raise ValueError
            yield name, count, milliseconds(p95), limit
        if next(samples, None) is not None:
            raise ValueError
    with (search / "search-stages.csv").open(newline="", encoding="utf-8") as stream:
        yield from measured_frames(csv.DictReader(stream), set(search_keys()))
    displays = set()
    for file, prefix in (("capture.csv", ""), ("capture-worker.csv", "worker_")):
        keys = {(pair, 0, mode) for pair in range(100) for mode in ("Live", "Frozen")}
        with (capture / file).open(newline="", encoding="utf-8") as stream:
            rows = csv.DictReader(stream, strict=True)
            if rows.fieldnames not in (CAPTURE_COLUMNS, CAPTURE_COLUMNS + ["selection_ms"]):
                raise ValueError
            for name, count, p95, limit in measured_frames(rows, keys, displays=displays):
                yield prefix + name, count, p95, limit
            # The original single-route report predates both the selection and worker measurements.
            if "selection_ms" not in rows.fieldnames:
                if prefix or (capture / "capture-worker.csv").exists():
                    raise ValueError
                return


def main():
    """Exit 0 for a full pass, 1 for missed targets and 2 for incomplete or invalid input."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("cycles", "search", "capture"):
        parser.add_argument(name, type=Path, help=f"Directory containing {name} CSV output")
    args = parser.parse_args()
    try:
        results = list(measurements(args.cycles, args.search, args.capture))
    except (OSError, csv.Error, KeyError, ValueError, IndexError, TypeError, RuntimeError):
        parser.error("Missing, malformed or incomplete synthetic measurement series.")
    failed = False
    print("Headless only. Native input and display latency require separate checks.")
    for name, count, p95, limit in results:
        failed |= p95 > limit
        print(f"{'MISS' if p95 > limit else 'PASS'} {name:<24} n={count:5} p95={p95:8.3f} ms  target={limit} ms")
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
