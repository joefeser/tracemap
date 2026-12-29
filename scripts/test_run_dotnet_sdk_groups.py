"""Synthetic controls for the two-host VSTest runner."""
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

if __package__:
    from . import run_dotnet_sdk_groups as runner
else:
    import run_dotnet_sdk_groups as runner


class SdkGroupsTests(unittest.TestCase):
    def test_all_arms_are_partitioned_including_reduced_and_catch_all(self):
        for lane in ("", "FullyQualifiedName~A|FullyQualifiedName~B",
                     "FullyQualifiedName~A&FullyQualifiedName!~X|FullyQualifiedName~B&FullyQualifiedName!~X",
                     "FullyQualifiedName!~A&FullyQualifiedName!~B"):
            for group, expression in runner.filters(lane):
                predicate = "SdkGroup=SqlMatrix" if group == "sql" else "SdkGroup!=SqlMatrix"
                self.assertEqual([f"{arm}&{predicate}" if arm else predicate for arm in lane.split("|")],
                                 expression.split("|"))

    def test_invalid_arms_refused(self):
        for lane in ("A|", "(A|B)", "A||B", "A&&B", "A&", r"A\|B"):
            with self.assertRaises(ValueError):
                list(runner.filters(lane))

    def run_pair(self, outcomes, lane="FullyQualifiedName~A", *, require_both=False):
        with tempfile.TemporaryDirectory() as temp:
            def run(command, *, cwd):
                self.assertEqual(Path(__file__).resolve().parents[1], cwd)
                self.assertEqual(["dotnet", "test", "src/dotnet/TraceMap.sln", "--no-build"],
                                 command[:4])
                code, total = outcomes.pop(0)
                name = command[command.index("--logger") + 1].split("=")[1]
                if isinstance(total, str):
                    (Path(temp) / name).write_text(total)
                elif total is not None:
                    rows = '<UnitTestResult testName="Example" outcome="Passed"/>' * total
                    (Path(temp) / name).write_text(
                        f'<TestRun><Results>{rows}</Results><ResultSummary><Counters total="{total}"/></ResultSummary></TestRun>')
                return subprocess.CompletedProcess(command, code)

            flags = ["--require-both"] if require_both else []
            with patch("sys.argv", ["runner", "--filter", lane, "--results-directory", temp, *flags]), \
                    patch.object(runner.subprocess, "run", side_effect=run):
                result = runner.main()
            self.assertFalse(outcomes)
            return result, sorted(p.name for p in Path(temp).glob("*.trx"))

    def test_windows_sql_lane_requires_both_hosts(self):
        workflow = Path(__file__).resolve().parents[1] / ".github/workflows/sql-database-compatibility.yml"
        lane, = [line for line in workflow.read_text(encoding="utf-8").splitlines()
                 if "FullyQualifiedName~SqlDatabaseMatrixTests" in line]
        self.assertIn("python scripts/run_dotnet_sdk_groups.py --require-both --filter", lane)
        expression = lane.split('"')[1]
        for counts, expected in [((265, 28), 0), ((293, 0), 1), ((0, 293), 1)]:
            self.assertEqual(expected, self.run_pair([(0, n) for n in counts], expression,
                                                     require_both=True)[0])

    def test_empty_is_not_a_weight_receipt_or_a_full_pass(self):
        self.assertEqual((0, ["default.trx"]), self.run_pair([(0, 3), (0, 0)]))
        self.assertEqual((0, ["sql.trx"]), self.run_pair([(0, 0), (0, 3)]))
        self.assertEqual(1, self.run_pair([(0, 0), (0, 0)])[0])
        self.assertEqual(1, self.run_pair([(0, 3), (0, 0)], lane="")[0])

    def test_other_group_cannot_hide_failure_or_missing_receipt(self):
        for bad in [(1, 1), (0, None), (0, "<"), (0, "<TestRun/>"),
                    (0, '<TestRun><ResultSummary><Counters total="1"/></ResultSummary></TestRun>')]:
            self.assertEqual(1, self.run_pair([bad, (0, 1)])[0])
            self.assertEqual(1, self.run_pair([(0, 1), bad])[0])

    def test_pinned_theory_in_wrong_host(self):
        name = "Net45.Public_overloads_survive_every_applicable_mode_and_retained_report(vb)"
        xml = (f'<TestRun><Results><UnitTestResult testName="{name}" outcome="Passed"/></Results>'
               '<ResultSummary><Counters total="1"/></ResultSummary></TestRun>')
        self.assertEqual(1, self.run_pair([(0, xml), (0, 0)])[0])
        self.assertEqual(0, self.run_pair([(0, 0), (0, xml)])[0])

    def test_stale_second_receipt_prevents_both_launches(self):
        with tempfile.TemporaryDirectory() as temp:
            (Path(temp) / "sql.trx").touch()
            with patch("sys.argv", ["runner", "--results-directory", temp]), \
                    patch.object(runner.subprocess, "run") as run, self.assertRaises(FileExistsError):
                runner.main()
            run.assert_not_called()


if __name__ == "__main__":
    unittest.main()
