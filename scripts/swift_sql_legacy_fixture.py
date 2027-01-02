"""Rebuild the public Swift SQL compatibility fixture from the pinned sample scan."""

import argparse
import hashlib
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scan", type=Path, help="0.1.0 scan of samples/swift-sql-engine-attribution")
    args = parser.parse_args()
    manifest = json.loads((args.scan / "scan-manifest.json").read_bytes())
    if manifest["scannerVersion"] != "tracemap-swift/0.1.0":
        parser.error("expected the 0.1.0 adapter")
    fields = ("evidence", "evidenceTier", "factType", "properties", "ruleId", "targetSymbol")
    rows = []
    with (args.scan / "facts.ndjson").open(encoding="utf-8") as facts:
        for line in facts:
            fact = json.loads(line)
            if fact["ruleId"] == "swift.storage.sqlite.sql.v1":
                rows.append({key: fact[key] for key in fields})
    if len(rows) != 16:
        parser.error("expected 16 public sample SQL facts")
    rows.sort(key=lambda row: (row["evidence"]["filePath"], row["evidence"]["startLine"], row["factType"]))
    projected = json.dumps(rows, sort_keys=True, separators=(",", ":")).encode("utf-8")
    digest = hashlib.sha256(projected).hexdigest()
    # Never print a different scan under this frozen public fixture's provenance.
    if digest != "3011e26f233a0f0c9404e828e86d619d3f4761d9e2d7ff1749688fe91d1fad50":
        parser.error("projection differs from the reviewed 0.1.0 sample")
    source = {
        "generatorSha256": hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
        "boundedInputSha256": digest,
        "extractor": "swift.scaffold 0.1.0",
        "producer": "unmodified adapter built from dev 2a43954cf4f6c95a3c69ca5bc093d5a042659ba7",
        "projection": "Every SQL row the 0.1.0 adapter emitted for the sample, with factId, scanId, repo, commitSha and supportingFactIds removed. All other fields are the 0.1.0 values. No raw SQL is stored.",
        "sample": "samples/swift-sql-engine-attribution",
        "scannerVersion": manifest["scannerVersion"],
    }
    fixture = {"rows": rows, "schema": "tracemap-swift.sql-legacy-round-trip.v1", "source": source}
    print(json.dumps(fixture, sort_keys=True, indent=2))


if __name__ == "__main__":
    main()
