"""FatProxy 戦術・フォーメーション係数の CMA-ES 最適化と比較検証 CLI。

    make tactics-cmaes TACTICS_ARGS="--generations 10 --opponent-mode selfplay --swap-sides"
    make tactics-compare TACTICS_ARGS="--left-params runs/tactics/best_params.json --matches 4"

事前に `make agent-build` で .NET エージェントをビルドし、`make server-fast` でサーバーを起動しておく。
最良 JSON はそのまま `Rcss3d.Agent --tactics-params` へ渡せる。
"""

from __future__ import annotations

import argparse
import json
import shlex
import sys
from pathlib import Path

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from tactics.match_runner import (  # noqa: E402
    PROXY_MODES,
    MatchConfig,
    MatchRunner,
    RecoveringMatchRunner,
    ServerMatchRunner,
    command_server_restarter,
)
from tactics.optimizer import OPPONENT_MODES, TacticsOptimizerConfig, compare_tactics, optimize_tactics  # noqa: E402
from tactics.space import INIT_MODES, TACTICS_SPACE  # noqa: E402


DEFAULT_MATCH_RETRIES = 2


def _add_match_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--players", type=int, default=3, help="1 チームの人数（1〜11）")
    p.add_argument("--duration", type=float, default=45.0, help="1 試合のシミュレーション時間(s)")
    p.add_argument("--no-fat-proxy", action="store_true", help="FatProxy を使わず通常モード（関節制御）で実行する")
    p.add_argument("--proxy-mode", choices=PROXY_MODES, default="builtin",
                   help="builtin: 内蔵ブリッジを自動起動 / direct: 既存の外部プロキシ（--agent-port）へ直結")
    p.add_argument("--host", default="127.0.0.1")
    p.add_argument("--agent-port", type=int, default=3100)
    p.add_argument("--monitor-port", type=int, default=3200)
    p.add_argument("--agent-cmd", nargs="+", default=None, help="エージェント起動コマンド（既定: ビルド済み DLL を dotnet で実行）")
    p.add_argument("--restart-server-cmd", default=None, metavar="CMD",
                   help="試合が失敗したときにサーバーを作り直すコマンド（指定時のみ再起動して同じ試合をやり直す）")
    p.add_argument("--match-retries", type=int, default=None,
                   help=f"1 試合あたりのやり直し回数（--restart-server-cmd と併用、既定 {DEFAULT_MATCH_RETRIES}）")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="command", required=True)

    o = sub.add_parser("optimize", help="CMA-ES で戦術係数を最適化する")
    o.add_argument("--generations", type=int, default=20, help="1 ラン（リスタートごと）あたりの最大世代数")
    o.add_argument("--popsize", type=int, default=None)
    o.add_argument("--sigma0", type=float, default=0.3)
    o.add_argument("--restarts", type=int, default=0, help="IPOP リスタート回数")
    o.add_argument("--stagnation-gens", type=int, default=0, help="0 で停滞打ち切りなし")
    o.add_argument("--seed", type=int, default=1)
    o.add_argument("--init-mode", choices=INIT_MODES, default="default")
    o.add_argument("--init-params", type=Path, default=None, help="初期点・ベースラインにする JSON（--init-mode より優先）")
    o.add_argument("--opponent-mode", choices=OPPONENT_MODES, default="fixed")
    o.add_argument("--swap-sides", action="store_true", help="左右を入れ替えた試合も行い平均する")
    o.add_argument("--repeats", type=int, default=1, help="1 評価あたりの対戦回数（--swap-sides なら 1 回 = 左右 2 試合）")
    o.add_argument("--out-dir", type=Path, default=Path("runs") / "tactics")
    o.add_argument("--resume", action="store_true", help="--out-dir の checkpoint.pkl から中断した次の世代を再開する")
    _add_match_args(o)

    c = sub.add_parser("compare", help="2 つの戦術パラメータを対戦させて比較する")
    c.add_argument("--left-params", type=Path, default=None, help="評価対象（未指定は既定値）")
    c.add_argument("--right-params", type=Path, default=None, help="比較相手（未指定は既定値）")
    c.add_argument("--matches", type=int, default=2)
    c.add_argument("--swap-sides", action=argparse.BooleanOptionalAction, default=True)
    c.add_argument("--out", type=Path, default=None, help="JSON レポートの出力先")
    _add_match_args(c)
    return p


def _runner(args: argparse.Namespace) -> MatchRunner:
    runner = ServerMatchRunner(MatchConfig(
        players_per_team=args.players,
        match_duration_s=args.duration,
        fat_proxy=not args.no_fat_proxy,
        proxy_mode=args.proxy_mode,
        host=args.host,
        agent_port=args.agent_port,
        monitor_port=args.monitor_port,
        agent_cmd=args.agent_cmd,
    ))
    if not args.restart_server_cmd:
        if args.match_retries is not None:
            raise ValueError("--match-retries requires --restart-server-cmd")
        return runner
    restart = command_server_restarter(shlex.split(args.restart_server_cmd), args.host, args.monitor_port)
    retries = DEFAULT_MATCH_RETRIES if args.match_retries is None else args.match_retries
    return RecoveringMatchRunner(runner, restart, max_retries=retries)


def _match_settings(args: argparse.Namespace) -> dict[str, object]:
    """再開時に一致を確認する試合条件（変えるとスコアの意味が変わるもの）。"""
    return {"players": args.players, "duration": args.duration, "fat_proxy": not args.no_fat_proxy,
            "agent_cmd": args.agent_cmd}


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        runner = _runner(args)
        if args.command == "optimize":
            x0 = TACTICS_SPACE.initial_unit(args.init_mode, args.seed, args.init_params)
            baseline = TACTICS_SPACE.load_params(args.init_params) if args.init_params else None
            config = TacticsOptimizerConfig(
                generations=args.generations, popsize=args.popsize, sigma0=args.sigma0, restarts=args.restarts,
                stagnation_gens=args.stagnation_gens, seed=args.seed, opponent_mode=args.opponent_mode,
                swap_sides=args.swap_sides, repeats=args.repeats, output_dir=args.out_dir, resume=args.resume,
                match_settings=_match_settings(args),
            )
            optimize_tactics(runner, TACTICS_SPACE, x0, config, baseline_params=baseline)
            print(f"best parameters: {config.output_dir / 'best_params.json'}")
            return 0
        left = TACTICS_SPACE.load_params(args.left_params) if args.left_params else TACTICS_SPACE.defaults()
        right = TACTICS_SPACE.load_params(args.right_params) if args.right_params else TACTICS_SPACE.defaults()
        report = compare_tactics(runner, {**TACTICS_SPACE.defaults(), **left}, {**TACTICS_SPACE.defaults(), **right},
                                 args.matches, args.swap_sides)
        print(json.dumps({k: v for k, v in report.items() if k != "per_match"}, indent=2))
        if args.out is not None:
            args.out.parent.mkdir(parents=True, exist_ok=True)
            args.out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8", newline="\n")
        return 0
    except (ValueError, OSError, RuntimeError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
