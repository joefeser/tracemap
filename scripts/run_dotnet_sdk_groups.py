#!/usr/bin/env python3
"""Run a built TraceMap solution in separate VSTest processes per SDK group."""

import argparse
from pathlib import Path
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET


def filters(lane):
    # The selector emits an OR of conjunctions. Qualify *every* arm, including
    # the catch-all's negative predicates. Unmarked/new tests stay in default.
    arms = lane.split("|") if lane else [""]
    if lane and (any(not term.strip() for arm in arms for term in arm.split("&"))
                 or any(ch in lane for ch in "()\\")):
        raise ValueError("expected a selector filter (OR of conjunctions)")
    for group, predicate in (("default", "SdkGroup!=SqlMatrix"), ("sql", "SdkGroup=SqlMatrix")):
        yield group, "|".join(f"{arm}&{predicate}" if arm else predicate for arm in arms)


def receipt_count(path, group):
    data = path.read_bytes()
    if b"<!DOCTYPE" in data or b"<!ENTITY" in data:
        raise ValueError("unexpected document type")
    root = ET.fromstring(data)
    counts = root.find("./{*}ResultSummary/{*}Counters")
    rows = root.findall("./{*}Results/{*}UnitTestResult")
    if counts is None or int(counts.get("total", "-1")) != len(rows):
        raise ValueError("missing or inconsistent result count")
    # A filtered shard can legitimately have an empty half. Independently
    # catch missing/misspelled traits on known pinned semantic probes.
    for row in rows:
        name = row.get("testName", "").partition("(")[0]
        if not name or row.get("outcome") not in {"Passed", "NotExecuted"}:
            raise ValueError("invalid or unsuccessful test result")
        if group == "default" and name.endswith((
                ".Public_overloads_survive_every_applicable_mode_and_retained_report",
                ".Named_public_controls_preserve_hash_only_state_and_mutation_boundaries",
                ".Csharp_compiler_array_shapes_retain_only_string_compositions")):
            raise ValueError(f"pinned test ran in default host: {name}")
    return len(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--filter", default="", help="filter from select_dotnet_test_lane.py")
    parser.add_argument("--results-directory", type=Path)
    parser.add_argument("--require-both", action="store_true",
                        help="fail if a known mixed lane loses either SDK group")
    args = parser.parse_args()
    results = args.results_directory or Path(tempfile.mkdtemp(prefix="tracemap-trx-"))
    results = results.resolve()
    results.mkdir(parents=True, exist_ok=True)
    failed = False
    total = 0
    groups = list(filters(args.filter))
    for group, _ in groups:
        for suffix in ("trx", "empty"):
            path = results / f"{group}.{suffix}"
            if path.exists() or path.is_symlink():
                raise FileExistsError(path)
    for group, expression in groups:
        receipt = results / f"{group}.trx"
        empty = receipt.with_suffix(".empty")
        print(f"Testing SDK group: {group}", flush=True)
        run = subprocess.run(["dotnet", "test", "src/dotnet/TraceMap.sln", "--no-build",
                              "--filter", expression, "--logger", f"trx;LogFileName={receipt.name}",
                              "--results-directory", str(results)], cwd=Path(__file__).resolve().parents[1])
        if run.returncode or not receipt.is_file():
            failed = True
            continue
        # An individual shard may have an empty half, but not two empty halves.
        try:
            count = receipt_count(receipt, group)
        except (OSError, ET.ParseError, ValueError) as error:
            print(f"{receipt}: {error}", file=sys.stderr)
            failed = True
            continue
        total += count
        if not count:
            # Empty halves are diagnostic only, never weight-generator inputs.
            receipt.rename(empty)
            if not args.filter or args.require_both:
                failed = True
    print(f"SDK groups: {total} cases in successful hosts; receipts: {results}")
    return 1 if failed or not total else 0


if __name__ == "__main__":
    raise SystemExit(main())
