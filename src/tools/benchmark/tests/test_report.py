import csv
import json

from benchmark.metrics import BenchmarkReport, MatchResult, summarize_matches
from benchmark.report import format_summary_table, write_csv, write_json


def test_report_writers_and_summary_table(tmp_path):
    matches = (
        MatchResult(0, False, 2, 1, 0.65, 0.35, 3.2, 1, 2, 0, 1, 120.0, 500),
        MatchResult(1, True, 1, 1, 0.50, 0.50, 0.0, 0, 1, 1, 0, 120.0, 500),
    )
    report = BenchmarkReport(
        team_a_name="Candidate",
        team_b_name="Baseline",
        players_per_team=11,
        halves=2,
        half_duration_s=60.0,
        swap_sides=True,
        summary=summarize_matches(matches),
        matches=matches,
    )

    json_path = write_json(report, tmp_path / "summary.json")
    csv_path = write_csv(report, tmp_path / "matches.csv")

    parsed = json.loads(json_path.read_text(encoding="utf-8"))
    assert parsed["team_a"] == "Candidate"
    assert parsed["summary"]["wins"] == 1 and parsed["summary"]["draws"] == 1
    assert len(parsed["matches"]) == 2
    assert b"\r\n" not in json_path.read_bytes()

    with open(csv_path, encoding="utf-8", newline="") as f:
        rows = list(csv.DictReader(f))
    assert len(rows) == 2
    assert rows[0]["outcome"] == "win" and rows[1]["swapped"] == "True"
    assert b"\r\n" not in csv_path.read_bytes()

    table = format_summary_table(report)
    assert "Candidate vs Baseline" in table
    assert "1-1-0 (50.0%)" in table
    assert "R (swapped)" in table
