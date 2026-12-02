"""左右対称性拡張 PPO で歩行方策を学習し、任意で ONNX へ書き出す CLI。

    uv run --project src/tools --group rl python src/tools/rl/train_ppo.py --total-timesteps 200000 --export-onnx

事前に `make server-fast` で高速モードのサーバーを起動しておく（エージェントポート 3100・モニターポート 3200 に接続する）。
書き出した ONNX は `Rcss3d.Agent --walk-onnx <path>`（`--walk` または `--soccer` と併用）で使う。
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path
from typing import Callable

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import gymnasium as gym

from rl.agent_client import AgentClient
from rl.env import EnvConfig, MonitorGateway, Rcss3dWalkEnv
from rl.export_onnx import export_policy
from rl.symmetry import SymmetricPPO

REPO_ROOT = Path(__file__).resolve().parents[3]
DEFAULT_SAVE_DIR = REPO_ROOT / "runs" / "rl" / "ppo"


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--total-timesteps", type=int, default=100_000)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--save-dir", type=Path, default=DEFAULT_SAVE_DIR, help="既定: runs/rl/ppo")
    p.add_argument("--symmetry-weight", type=float, default=1.0, help="鏡像一致損失の重み（0 で通常の PPO）")
    p.add_argument("--symmetry-epochs", type=int, default=1, help="更新ごとの鏡像一致損失の周回数")
    p.add_argument("--export-onnx", nargs="?", const="", default=None, metavar="PATH", help="学習後に ONNX を書き出す（既定パス: <save-dir>/walk_policy.onnx）")
    p.add_argument("--n-steps", type=int, default=2048)
    p.add_argument("--batch-size", type=int, default=64)
    p.add_argument("--learning-rate", type=float, default=3e-4)
    p.add_argument("--episode-steps", type=int, default=500, help="1 エピソードの最大サイクル数（50 Hz）")
    p.add_argument("--host", default="localhost")
    p.add_argument("--agent-port", type=int, default=3100)
    p.add_argument("--monitor-port", type=int, default=3200)
    p.add_argument("--team", default="RL")
    p.add_argument("--unum", type=int, default=2)
    p.add_argument("--type", type=int, default=None, dest="robot_type", choices=range(5), help="NAO 異種タイプ 0-4")
    return p


def make_env(args: argparse.Namespace) -> Rcss3dWalkEnv:
    config = EnvConfig(team=args.team, unum=args.unum, episode_steps=args.episode_steps)
    agent = AgentClient(args.host, args.agent_port, args.team, args.unum, args.robot_type)
    monitor = MonitorGateway(args.host, args.monitor_port, args.unum, config.side)
    return Rcss3dWalkEnv(agent, monitor, config)


def train(args: argparse.Namespace, env: gym.Env) -> dict[str, Path]:
    """`env` で学習し、モデル（と任意で ONNX）を `save_dir` へ保存して出力パスを返す。"""
    model = SymmetricPPO(
        "MlpPolicy",
        env,
        symmetry_weight=args.symmetry_weight,
        symmetry_epochs=args.symmetry_epochs,
        n_steps=args.n_steps,
        batch_size=args.batch_size,
        learning_rate=args.learning_rate,
        seed=args.seed,
        device="cpu",
        verbose=1,
    )
    model.learn(total_timesteps=args.total_timesteps)
    args.save_dir.mkdir(parents=True, exist_ok=True)
    outputs = {"model": args.save_dir / "model.zip"}
    model.save(outputs["model"])
    if args.export_onnx is not None:
        onnx_path = Path(args.export_onnx) if args.export_onnx else args.save_dir / "walk_policy.onnx"
        outputs["onnx"] = export_policy(model, onnx_path)
    return outputs


def main(argv: list[str] | None = None, env_factory: Callable[[argparse.Namespace], gym.Env] = make_env) -> int:
    args = build_parser().parse_args(argv)
    env = env_factory(args)
    try:
        outputs = train(args, env)
    except (ConnectionError, TimeoutError, OSError) as exc:
        print(f"Server connection error: {exc}", file=sys.stderr)
        return 1
    finally:
        env.close()
    for name, path in outputs.items():
        print(f"Saved {name}: {path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
