#!/usr/bin/env python3
"""Bounded native producer/acceptance compatibility. No SQL or upstream fetch.

Uses the existing CI-built CLI and emits only the native provenance-bound receipts.
This does not run a test suite, publish an aggregate clean verdict, or execute fixtures.
"""
import argparse
from pathlib import Path
import public_acceptance as acceptance


def run(output, gates=None):
    acceptance.require(not output.is_relative_to(acceptance.ROOT.resolve()), 'external output required')
    revision, sources = acceptance.source_snapshot()
    cli = acceptance.ROOT / 'src/dotnet/TraceMap.Cli/bin/Debug/net10.0/tracemap.dll'
    acceptance.require(cli.is_file(), 'build the Debug CLI before native compatibility')
    binaries = {p.name: acceptance.sha(p) for p in cli.parent.glob('*.dll')}
    output.mkdir(parents=True, exist_ok=False)
    helpers = acceptance.load('compatibility_helpers', acceptance.ROOT / 'scripts/sqlserver-parameter-evidence/smoke.py')
    verified = acceptance.native_gates(output, revision, helpers, selected=gates)
    acceptance.require(acceptance.source_snapshot() == (revision, sources), 'source drift during compatibility')
    acceptance.require(binaries == {p.name: acceptance.sha(p) for p in cli.parent.glob('*.dll')}, 'binary drift during compatibility')
    if gates is None:
        print('Four native serialized producer contracts verified; partial evidence; SQL NOT RUN')
    else:
        print(f"{len(verified)} native serialized producer contract(s) verified ({', '.join(verified)}); partial evidence; SQL NOT RUN")


def parse_gates(raw):
    if raw is None:
        return None
    parts = [part.strip() for part in raw.split(',') if part.strip()]
    acceptance.require(len(parts) > 0, 'empty --gates value')
    acceptance.require(len(set(parts)) == len(parts), 'duplicate --gates value')
    acceptance.require(all(part in acceptance.GATES for part in parts), 'unknown --gates value')
    return tuple(parts)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--gates', default=None, help='optional comma-separated gate subset (default: all four)')
    parsed = parser.parse_args()
    run(parsed.output.resolve(), gates=parse_gates(parsed.gates))
