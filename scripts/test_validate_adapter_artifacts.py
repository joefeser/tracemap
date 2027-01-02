#!/usr/bin/env python3

from __future__ import annotations

import importlib.util
import json
import sqlite3
import tempfile
import unittest
from contextlib import closing
from pathlib import Path


SCRIPT = Path(__file__).with_name("validate-adapter-artifacts.py")
SPEC = importlib.util.spec_from_file_location("validate_adapter_artifacts", SCRIPT)
assert SPEC and SPEC.loader
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class AdapterArtifactValidatorTests(unittest.TestCase):
    def test_only_correlated_structural_route_values_are_exempt(self) -> None:
        props = dict(methodName="profile", targetSymbol="users.profile", httpMethod="GET",
                     routeTemplate="/{uid}", normalizedPathTemplate="/users/{uid}", normalizedPathKey="/users/{}")
        fact = dict(properties=props, factType="HttpRouteBinding", targetSymbol="users.profile",
                    ruleId="python.integration.fastapi.v1", evidenceTier="Tier2Structural",
                    evidence={"extractorId": "PythonAstExtractor"})
        self.assertEqual([], list(MODULE.property_categories(fact)))
        flask = dict(fact, ruleId="python.integration.flask.v1",
                     properties=dict(props, routeTemplate="/users/<int:uid>"))
        self.assertEqual([], list(MODULE.property_categories(flask)))
        for change in (dict(factType="Other"), dict(ruleId="other.v1"), dict(evidence={}),
                       dict(evidenceTier="Tier3SyntaxOrTextual"), dict(targetSymbol="wrong")):
            self.assertIn("local-absolute-path", MODULE.property_categories(dict(fact, **change)))
        for extra in ({"other": "/users/{uid}"}, {"nested": props}, {"/users/{uid}": "value"},
                      {"normalizedPathKey": "/wrong"}, {"routeTemplate": ["/users/{}"]}):
            self.assertIn("local-absolute-path", MODULE.property_categories(dict(fact, properties=props | extra)))

        for path in ("/home/test/file", "/private/tmp/data", "/users/alice", "/users/me/.key",
                     "/users/{uid}/../x", "/users/%2e%2e", "prefix=/tmp/test", "/users/<int:id>/home/test",
                     "/api/private/tmp/data", r"C:\Users\alice\file", "/api/C:/temp/file", r"\\server\share"):
            for field in MODULE.ROUTE_FIELDS:
                with self.subTest(path=path, field=field):
                    # Keep the other fields benign so they cannot mask a missed detection.
                    bad = dict(fact, properties={field: path})
                    self.assertIn("local-absolute-path", MODULE.property_categories(bad))
        ambiguous = dict(props, routeTemplate="/alice", normalizedPathKey="/users/alice",
                         normalizedPathTemplate="/users/alice")
        self.assertIn("local-absolute-path", MODULE.property_categories(dict(fact, properties=ambiguous)))

    def test_valid_minimum_output_passes(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output)
            self.assertEqual([], MODULE.validate_output(output))

    def test_missing_extractor_provenance_column_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output, include_extractor_columns=False)
            errors = MODULE.validate_output(output)
            self.assertTrue(any("extractor_id" in error for error in errors), errors)

    def test_absolute_evidence_path_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output, file_path="/opt/build/private.cs")
            errors = MODULE.validate_output(output)
            self.assertTrue(any("repo-relative" in error for error in errors), errors)

    def test_windows_absolute_evidence_path_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output, file_path=r"C:\Users\example\private\source.cs")
            errors = MODULE.validate_output(output)
            self.assertTrue(any("repo-relative" in error for error in errors), errors)

    def test_sqlite_fact_field_mismatch_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output)
            with closing(sqlite3.connect(output / "index.sqlite")) as connection, connection:
                connection.execute("update facts set fact_type = ?", ("DifferentFactType",))
            errors = MODULE.validate_output(output)
            self.assertTrue(any("fact mismatch" in error for error in errors), errors)

    def test_sqlite_properties_mismatch_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output)
            with closing(sqlite3.connect(output / "index.sqlite")) as connection, connection:
                connection.execute("update facts set properties_json = ?", ('{"different":true}',))
            errors = MODULE.validate_output(output)
            self.assertTrue(any("fact mismatch" in error for error in errors), errors)

    def test_canonical_extractor_provenance_columns_are_not_null(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            self.write_output(output)
            with closing(sqlite3.connect(output / "index.sqlite")) as connection, connection:
                columns = {row[1]: row[3] for row in connection.execute("pragma table_info(facts)")}
            self.assertEqual(1, columns["extractor_id"])
            self.assertEqual(1, columns["extractor_version"])

    def write_output(self, output: Path, include_extractor_columns: bool = True, file_path: str = "src/Test.cs") -> None:
        (output / "logs").mkdir()
        manifest = {
            "scanId": "scan-1",
            "repoName": "fixture",
            "commitSha": "1" * 40,
            "scannerVersion": "test/1.0",
            "scannedAt": "2026-01-01T00:00:00Z",
            "analysisLevel": "Level3SyntaxAnalysis",
            "buildStatus": "NotRun",
            "knownGaps": [],
            "sourceSnapshotDigest": "2" * 64,
        }
        fact = {
            "factId": "fact-1",
            "scanId": "scan-1",
            "repo": "fixture",
            "commitSha": "1" * 40,
            "projectPath": None,
            "factType": "FileInventoried",
            "ruleId": "project.file.v1",
            "evidenceTier": "Tier3SyntaxOrTextual",
            "sourceSymbol": None,
            "targetSymbol": None,
            "contractElement": None,
            "evidence": {
                "filePath": file_path,
                "startLine": 1,
                "endLine": 1,
                "snippetHash": None,
                "extractorId": "fixture",
                "extractorVersion": "1.0",
            },
            "properties": {},
        }
        (output / "scan-manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
        (output / "facts.ndjson").write_text(json.dumps(fact) + "\n", encoding="utf-8")
        (output / "report.md").write_text("# report\n", encoding="utf-8")
        (output / "logs/analyzer.log").write_text("complete\n", encoding="utf-8")
        connection = sqlite3.connect(output / "index.sqlite")
        connection.executescript((MODULE.repo_root() / "contracts/artifacts/index-sqlite.v1.sql").read_text(encoding="utf-8"))
        if not include_extractor_columns:
            connection.execute("alter table facts drop column extractor_id")
        connection.execute(
            "insert into scan_manifest values (?, ?, ?, ?, ?, ?, ?, ?)",
            ("scan-1", "fixture", "1" * 40, "test/1.0", manifest["scannedAt"], manifest["analysisLevel"], manifest["buildStatus"], json.dumps(manifest)),
        )
        columns = (
            "fact_id, scan_id, repo, commit_sha, project_path, fact_type, rule_id, evidence_tier, "
            "source_symbol, target_symbol, contract_element, file_path, start_line, end_line, snippet_hash, "
            + ("extractor_id, " if include_extractor_columns else "")
            + "extractor_version, properties_json"
        )
        values = [
            "fact-1", "scan-1", "fixture", "1" * 40, None, "FileInventoried", "project.file.v1", "Tier3SyntaxOrTextual",
            None, None, None, file_path, 1, 1, None,
        ]
        if include_extractor_columns:
            values.append("fixture")
        values.extend(["1.0", "{}"])
        connection.execute(f"insert into facts ({columns}) values ({','.join('?' for _ in values)})", values)
        connection.commit()
        connection.close()


if __name__ == "__main__":
    unittest.main()
