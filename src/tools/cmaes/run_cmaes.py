"""CMA-ES で歩行・キック・起き上がりのパラメータを最適化する CLI。

    uv run --project src/tools --group cmaes python src/tools/cmaes/run_cmaes.py --task walk --generations 20
    cd src/tools && python -m cmaes.run_cmaes --task kick --init-mode rough

事前に `make agent-build` で .NET エージェントをビルドし、`make server-fast` で高速モードのサーバーを起動しておく。
`--servers N` を付けると高速モードのコンテナを N 台起動して並列に評価する（起動済みサーバーは不要。要 docker）。
最良パラメータ JSON はそのまま `Rcss3d.Agent --walk-params|--kick-params|--getup-params` へ渡せる。
"""

from __future__ import annotations

import argparse
import random
import sys
from pathlib import Path

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cmaes.cli_common import ANOMALY_DIR, add_episode_args, add_server_args, open_pool, validate_args  # noqa: E402
from cmaes.evaluators import TASKS  # noqa: E402
from cmaes.optimizer import STAGNATION_METRICS, OptimizerConfig, optimize  # noqa: E402
from cmaes.seeds import INIT_MODES, initial_point  # noqa: E402
from cmaes.space import get_space  # noqa: E402


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--task", choices=TASKS, required=True)
    p.add_argument("--generations", type=int, default=30, help="1 ラン（リスタートごと）あたりの最大世代数")
    p.add_argument("--popsize", type=int, default=None, help="個体数（既定: cma の 4+3ln(n)）")
    p.add_argument("--sigma0", type=float, default=0.3, help="初期ステップ幅（[0,1] 正規化空間）")
    p.add_argument("--restarts", type=int, default=0, help="IPOP リスタート回数（個体数を倍々にして再開）")
    p.add_argument("--stagnation-gens", type=int, default=0,
                   help="--stagnation-metric の値がこの世代数改善しなければ打ち切る（0 で無効）")
    p.add_argument("--stagnation-metric", choices=STAGNATION_METRICS, default="best",
                   help="停滞判定に使う値（best: 世代内の最良スコア / mean: 世代平均スコア）")
    p.add_argument("--min-sigma", type=float, default=0.0, help="σ がこれ未満になったら収束として打ち切る（0 で無効）")
    p.add_argument("--episodes-per-eval", type=int, default=1,
                   help="1 候補あたりの試行数（平均スコアで評価する）。getup は試行ごとに転倒方向 front/back を交互に"
                        "切り替えるので、両方向を同数ずつ評価できる偶数を推奨")
    p.add_argument("--confirm-evals", type=int, default=0,
                   help="新しい最良候補を別シードでこの回数だけ再評価し、平均が最良を上回ったときだけ更新する"
                        "（ベースラインも同じ回数で確認する。0 で無効）")
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--init-mode", choices=INIT_MODES, default="default")
    p.add_argument("--init-params", type=Path, default=None, help="初期点にする JSON（--init-mode より優先）")
    p.add_argument("--output-dir", type=Path, default=None, help="既定: runs/cmaes/<task>")
    add_episode_args(p)
    add_server_args(p)
    return p


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    space = get_space(args.task)
    try:
        validate_args(args)
        if args.episodes_per_eval < 1:
            raise ValueError("--episodes-per-eval must be >= 1")
        if args.confirm_evals < 0:
            raise ValueError("--confirm-evals must be >= 0")
        x0 = initial_point(space, args.init_mode, random.Random(args.seed), args.init_params)
        config = OptimizerConfig(
            generations=args.generations,
            popsize=args.popsize,
            sigma0=args.sigma0,
            restarts=args.restarts,
            stagnation_gens=args.stagnation_gens,
            stagnation_metric=args.stagnation_metric,
            min_sigma=args.min_sigma,
            confirm_evals=args.confirm_evals,
            seed=args.seed,
            output_dir=args.output_dir or Path("runs") / "cmaes" / args.task,
        )
    except (ValueError, OSError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    with open_pool(args, args.task, args.episodes_per_eval, anomaly_dir=config.output_dir / ANOMALY_DIR) as pool:
        optimize(pool, space, x0, config)
    print(f"best parameters: {config.output_dir / 'best_params.json'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
