"""ベンチマーク結果の JSON / CSV / サマリ表出力。"""

from __future__ import annotations

import csv
import json
from pathlib import Path

from .metrics import BenchmarkReport

CSV_COLUMNS = (
    "match_index",
    "swapped",
    "team_a_score",
    "team_b_score",
    "score_diff",
    "outcome",
    "team_a_attack_ratio",
    "team_b_attack_ratio",
    "ball_x_mean",
    "team_a_falls",
    "team_b_falls",
    "team_a_repositions",
    "team_b_repositions",
    "elapsed_sim_time",
    "ball_samples",
)


def write_json(report: BenchmarkReport, path: str | Path) -> Path:
    """レポート全体を整形済み JSON として保存する。"""
    target = Path(path)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(report.to_dict(), indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    return target


def write_csv(report: BenchmarkReport, path: str | Path) -> Path:
    """1 試合 1 行の CSV を保存する。"""
    target = Path(path)
    target.parent.mkdir(parents=True, exist_ok=True)
    with open(target, "w", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=CSV_COLUMNS, lineterminator="\n")
        writer.writeheader()
        for match in report.matches:
            writer.writerow(match.to_dict())
    return target


def format_summary_table(report: BenchmarkReport) -> str:
    """端末表示・Markdown 貼付にそのまま使えるサマリ表と試合別一覧を返す。"""
    s = report.summary
    lines = [
        f"### Benchmark: {report.team_a_name} vs {report.team_b_name}"
        f" ({report.players_per_team}v{report.players_per_team}, {report.halves}x{report.half_duration_s:g}s,"
        f" {s.matches} matches)",
        "",
        "| 指標 | 値 |",
        "| --- | --- |",
        f"| 成績 (W-D-L / 勝率) | {s.wins}-{s.draws}-{s.losses} ({s.win_rate * 100:.1f}%) |",
        f"| 総得失点 (平均差) | {s.goals_for}-{s.goals_against} ({s.mean_score_diff:+.2f}) |",
        f"| 敵陣滞在率 (A / B) | {s.mean_team_a_attack_ratio * 100:.1f}% / {s.mean_team_b_attack_ratio * 100:.1f}% |",
        f"| 平均ボール X (A 基準) | {s.mean_ball_x:+.2f} m |",
        f"| 平均転倒回数 (A / B) | {s.mean_team_a_falls:.2f} / {s.mean_team_b_falls:.2f} |",
        f"| 平均反則移動回数 (A / B) | {s.mean_team_a_repositions:.2f} / {s.mean_team_b_repositions:.2f} |",
    ]
    if report.matches:
        lines.extend([
            "",
            "| # | Side | Score (A-B) | Outcome | Attack A | Falls (A/B) | Repos (A/B) | Sim(s) |",
            "| --- | --- | --- | --- | --- | --- | --- | --- |",
        ])
        for m in report.matches:
            side = "R (swapped)" if m.swapped else "L"
            lines.append(
                f"| {m.match_index} | {side} | {m.team_a_score}-{m.team_b_score} | {m.outcome} |"
                f" {m.team_a_attack_ratio * 100:.1f}% | {m.team_a_falls}/{m.team_b_falls} |"
                f" {m.team_a_repositions}/{m.team_b_repositions} | {m.elapsed_sim_time:.1f} |"
            )
    return "\n".join(lines)
