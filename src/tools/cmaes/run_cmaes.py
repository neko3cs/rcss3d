"""CMA-ES で歩行・キック・起き上がりのパラメータを最適化する CLI。

    uv run --project src/tools --group cmaes python src/tools/cmaes/run_cmaes.py --task walk --generations 20
    cd src/tools && python -m cmaes.run_cmaes --task kick --init-mode rough

事前に `make agent-build` で .NET エージェントをビルドし、`make server-fast` で高速モードのサーバーを起動しておく。
最良パラメータ JSON はそのまま `Rcss3d.Agent --walk-params|--kick-params|--getup-params` へ渡せる。
"""

from __future__ import annotations

import argparse
import random
import sys
from pathlib import Path

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cmaes.episodes import MonitorEpisodeRunner, default_agent_command  # noqa: E402
from cmaes.evaluators import TASKS, create_evaluator  # noqa: E402
from cmaes.optimizer import OptimizerConfig, optimize  # noqa: E402
from cmaes.seeds import INIT_MODES, initial_point  # noqa: E402
from cmaes.space import get_space  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parents[3]


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--task", choices=TASKS, required=True)
    p.add_argument("--generations", type=int, default=30, help="1 ラン（リスタートごと）あたりの最大世代数")
    p.add_argument("--popsize", type=int, default=None, help="個体数（既定: cma の 4+3ln(n)）")
    p.add_argument("--sigma0", type=float, default=0.3, help="初期ステップ幅（[0,1] 正規化空間）")
    p.add_argument("--restarts", type=int, default=0, help="IPOP リスタート回数（個体数を倍々にして再開）")
    p.add_argument("--stagnation-gens", type=int, default=0, help="最良スコアがこの世代数改善しなければ打ち切る（0 で無効）")
    p.add_argument("--episode-sec", type=float, default=15.0, help="1 エピソードのシミュレーション時間(s)")
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--init-mode", choices=INIT_MODES, default="default")
    p.add_argument("--init-params", type=Path, default=None, help="初期点にする JSON（--init-mode より優先）")
    p.add_argument("--output-dir", type=Path, default=None, help="既定: runs/cmaes/<task>")
    p.add_argument("--host", default="localhost")
    p.add_argument("--agent-port", type=int, default=3100)
    p.add_argument("--monitor-port", type=int, default=3200)
    p.add_argument("--team", default="CMAES")
    p.add_argument("--unum", type=int, default=2)
    p.add_argument("--type", type=int, default=None, dest="robot_type", choices=range(5), help="NAO 異種タイプ 0-4")
    p.add_argument("--agent-cmd", nargs="+", default=None, help="エージェント起動コマンド（既定: ビルド済み DLL を dotnet で実行）")
    return p


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    space = get_space(args.task)
    try:
        x0 = initial_point(space, args.init_mode, random.Random(args.seed), args.init_params)
        config = OptimizerConfig(
            generations=args.generations,
            popsize=args.popsize,
            sigma0=args.sigma0,
            restarts=args.restarts,
            stagnation_gens=args.stagnation_gens,
            seed=args.seed,
            output_dir=args.output_dir or Path("runs") / "cmaes" / args.task,
        )
    except (ValueError, OSError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    runner = MonitorEpisodeRunner(
        host=args.host,
        agent_port=args.agent_port,
        monitor_port=args.monitor_port,
        team=args.team,
        unum=args.unum,
        agent_command=args.agent_cmd or default_agent_command(REPO_ROOT),
        robot_type=args.robot_type,
    )
    evaluator = create_evaluator(args.task, runner, args.episode_sec)
    optimize(evaluator, space, x0, config)
    print(f"best parameters: {config.output_dir / 'best_params.json'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
