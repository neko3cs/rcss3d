"""自動ベンチマーク・試合評価ランナー CLI。

使用例:
    make benchmark BENCH_ARGS="--matches 5 --players 11 --half-duration 300"
    make benchmark BENCH_ARGS="--left-args '--tactics-params runs/tactics/best_params.json' --matches 4 --players 3 --half-duration 45"
    make benchmark BENCH_ARGS="--preset bench_preset.json --out-dir runs/benchmark"

事前に `make agent-build` と `make server-fast`（または `make server`）を起動しておく。
"""

from __future__ import annotations

import argparse
import shlex
import sys
from pathlib import Path

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from benchmark.report import format_summary_table, write_csv, write_json  # noqa: E402
from benchmark.runner import BenchmarkConfig, ServerBenchmarkRunner, run_benchmark  # noqa: E402
from benchmark.team_spec import (  # noqa: E402
    TEAM_MODES,
    TeamSpec,
    load_benchmark_preset,
    load_team_preset,
    parse_args_text,
)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--preset", type=Path, default=None, help="A/B 比較用プリセット JSON（left / right を含む）")
    p.add_argument("--left-preset", type=Path, default=None, help="Team A プリセット JSON")
    p.add_argument("--right-preset", type=Path, default=None, help="Team B プリセット JSON")

    p.add_argument("--left-name", default=None, help="Team A の表示名（既定: Candidate）")
    p.add_argument("--right-name", default=None, help="Team B の表示名（既定: Baseline）")
    p.add_argument("--left-mode", choices=TEAM_MODES, default=None, help="Team A の起動モード")
    p.add_argument("--right-mode", choices=TEAM_MODES, default=None, help="Team B の起動モード")
    p.add_argument("--left-cmd", default=None, help="Team A の実行コマンド（空白区切り。過去ビルドや外部チーム指定用）")
    p.add_argument("--right-cmd", default=None, help="Team B の実行コマンド（空白区切り）")
    p.add_argument("--left-args", default=None, help="Team A へ渡す追加引数（例: '--tactics-params a.json'）")
    p.add_argument("--right-args", default=None, help="Team B へ渡す追加引数")

    p.add_argument("--matches", type=int, default=None, help="試合数（既定: 5）")
    p.add_argument("--players", type=int, default=None, help="1 チームの人数 1〜11（既定: 11）")
    p.add_argument("--half-duration", type=float, default=None, help="1 ハーフのシミュレーション時間(s)（既定: 300）")
    p.add_argument("--halves", type=int, choices=(1, 2), default=None, help="ハーフ数 1 または 2（既定: 2）")
    p.add_argument("--swap-sides", action=argparse.BooleanOptionalAction, default=None, help="奇数試合目で左右を入れ替える（既定: 有効）")
    p.add_argument("--spawn-interval", type=float, default=None, help="各エージェント起動間隔(s)（既定: 0.2）")

    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--agent-port", type=int, default=3100)
    p.add_argument("--monitor-port", type=int, default=3200)
    p.add_argument("--out-dir", type=Path, default=Path("runs") / "benchmark", help="レポート（summary.json / matches.csv / summary.md）出力先")
    p.add_argument("--no-write", action="store_true", help="ファイル保存せず標準出力のみに表示する")
    return p


def _apply_team_overrides(
    base: TeamSpec,
    *,
    name: str | None,
    mode: str | None,
    cmd: str | None,
    args_text: str | None,
) -> TeamSpec:
    return TeamSpec(
        name=name or base.name,
        mode=mode or base.mode,
        agent_cmd=tuple(shlex.split(cmd)) if cmd else base.agent_cmd,
        extra_args=(*base.extra_args, *parse_args_text(args_text)) if args_text else base.extra_args,
        robot_types=base.robot_types,
        cwd=base.cwd,
    )


def resolve_inputs(args: argparse.Namespace) -> tuple[TeamSpec, TeamSpec, BenchmarkConfig]:
    """CLI 引数とプリセット JSON を統合して `(team_a, team_b, config)` を構築する。"""
    overrides: dict = {}
    if args.preset is not None:
        team_a, team_b, overrides = load_benchmark_preset(args.preset)
    else:
        team_a = TeamSpec(name="Candidate")
        team_b = TeamSpec(name="Baseline")

    if args.left_preset is not None:
        team_a = load_team_preset(args.left_preset, default_name="Candidate")
    if args.right_preset is not None:
        team_b = load_team_preset(args.right_preset, default_name="Baseline")

    team_a = _apply_team_overrides(
        team_a, name=args.left_name, mode=args.left_mode, cmd=args.left_cmd, args_text=args.left_args
    )
    team_b = _apply_team_overrides(
        team_b, name=args.right_name, mode=args.right_mode, cmd=args.right_cmd, args_text=args.right_args
    )

    config = BenchmarkConfig(
        matches=args.matches if args.matches is not None else int(overrides.get("matches", 5)),
        players_per_team=args.players if args.players is not None else int(overrides.get("players", 11)),
        half_duration_s=(
            args.half_duration if args.half_duration is not None else float(overrides.get("half_duration_s", 300.0))
        ),
        halves=args.halves if args.halves is not None else int(overrides.get("halves", 2)),
        swap_sides=args.swap_sides if args.swap_sides is not None else bool(overrides.get("swap_sides", True)),
        host=args.host,
        agent_port=args.agent_port,
        monitor_port=args.monitor_port,
        spawn_interval_s=(
            args.spawn_interval if args.spawn_interval is not None else float(overrides.get("spawn_interval_s", 0.2))
        ),
    )
    return team_a, team_b, config


_RAW_VALUE_FLAGS = frozenset({"--left-args", "--right-args", "--left-cmd", "--right-cmd"})


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    """`--left-args '--tactics-params a.json'` のような `-` 始まりの値を許容して引数を解析する。"""
    raw = list(sys.argv[1:] if argv is None else argv)
    normalized: list[str] = []
    i = 0
    while i < len(raw):
        token = raw[i]
        if token in _RAW_VALUE_FLAGS and i + 1 < len(raw):
            normalized.append(f"{token}={raw[i + 1]}")
            i += 2
        else:
            normalized.append(token)
            i += 1
    return build_parser().parse_args(normalized)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        team_a, team_b, config = resolve_inputs(args)
        runner = ServerBenchmarkRunner(config)
        report = run_benchmark(runner, team_a, team_b, config)
        table = format_summary_table(report)
        print()
        print(table)
        if not args.no_write:
            out_dir: Path = args.out_dir
            json_path = write_json(report, out_dir / "summary.json")
            csv_path = write_csv(report, out_dir / "matches.csv")
            md_path = out_dir / "summary.md"
            md_path.write_text(table + "\n", encoding="utf-8", newline="\n")
            print(f"\nreports: {json_path}, {csv_path}, {md_path}")
        return 0
    except (ValueError, OSError, RuntimeError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
