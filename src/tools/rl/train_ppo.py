"""左右対称性拡張 PPO で歩行方策を学習し、任意で ONNX へ書き出す CLI。

    uv run --project src/tools --group rl python src/tools/rl/train_ppo.py --total-timesteps 200000 --export-onnx

カリキュラム例（フェーズ 1: 前進のみ → フェーズ 2: 全方位で継続学習）:

    ... train_ppo.py --command-mode forward --total-timesteps 1000000 --checkpoint-freq 100000
    ... train_ppo.py --command-mode omni --resume runs/rl/ppo/model.zip --total-timesteps 1000000 --export-onnx

事前に `make server-fast` で高速モードのサーバーを起動しておく（エージェントポート 3100・モニターポート 3200 に接続する）。
並列学習（`--num-envs N`）では環境 i がポート `3100 + i` / `3200 + i` へ接続する。`--spawn-servers` で N 台の
高速サーバーコンテナを自動起動し、終了時に削除する:

    ... train_ppo.py --num-envs 4 --spawn-servers --total-timesteps 1000000 --export-onnx

書き出した ONNX は `Rcss3d.Agent --walk-onnx <path>`（`--walk` または `--soccer` と併用）で使う。

残差学習（解析的 IK 歩行＋PPO の残差 ±15°）は `--base-mode ik_walk`（`--walk-params presets/cmaes/walk_type0.json` で
CMA-ES 済みの歩行パラメータを使える）。ONNX には `base_mode` が埋め込まれ、.NET 側が自動で残差推論に切り替える:

    ... train_ppo.py --base-mode ik_walk --walk-params presets/cmaes/walk_type0.json --total-timesteps 1000000 --export-onnx
"""

from __future__ import annotations

import argparse
import contextlib
import copy
import functools
import subprocess
import sys
from pathlib import Path
from typing import Callable

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import gymnasium as gym
from stable_baselines3.common.callbacks import BaseCallback
from stable_baselines3.common.monitor import Monitor
from stable_baselines3.common.vec_env import SubprocVecEnv, VecEnv

from rl.agent_client import AgentClient
from rl.env import BASE_MODES, COMMAND_MODES, EnvConfig, MonitorGateway, Rcss3dWalkEnv
from rl.export_onnx import export_policy
from rl.server_pool import FastServerPool
from rl.symmetry import SymmetricPPO

REPO_ROOT = Path(__file__).resolve().parents[3]
DEFAULT_SAVE_DIR = REPO_ROOT / "runs" / "rl" / "ppo"


def add_env_args(p: argparse.ArgumentParser) -> None:
    """環境（サーバー接続・エピソード・指令）の引数。`eval_policy` と共有する。"""
    p.add_argument("--episode-steps", type=int, default=500, help="1 エピソードの最大サイクル数（50 Hz）")
    p.add_argument("--command-mode", choices=COMMAND_MODES, default="omni", help="速度指令の生成方法（forward: 前進のみ / omni: 全方位）")
    p.add_argument("--host", default="localhost")
    p.add_argument("--agent-port", type=int, default=3100)
    p.add_argument("--monitor-port", type=int, default=3200)
    p.add_argument("--team", default="RL")
    p.add_argument("--unum", type=int, default=2)
    p.add_argument("--type", type=int, default=None, dest="robot_type", choices=range(5), help="NAO 異種タイプ 0-4")
    p.add_argument("--base-mode", choices=BASE_MODES, default="neutral", help="行動の基準（neutral: 中立姿勢 / ik_walk: IK 歩行への残差）")
    p.add_argument("--walk-params", type=Path, default=None, metavar="JSON", help="ik_walk の歩行パラメータ（例: presets/cmaes/walk_type0.json）")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--total-timesteps", type=int, default=100_000, help="今回の学習で追加するステップ数")
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--save-dir", type=Path, default=DEFAULT_SAVE_DIR, help="既定: runs/rl/ppo")
    p.add_argument("--symmetry-weight", type=float, default=1.0, help="鏡像一致損失の重み（0 で通常の PPO）")
    p.add_argument("--symmetry-epochs", type=int, default=1, help="更新ごとの鏡像一致損失の周回数")
    p.add_argument("--export-onnx", nargs="?", const="", default=None, metavar="PATH", help="学習後に ONNX を書き出す（既定パス: <save-dir>/walk_policy.onnx）")
    p.add_argument("--n-steps", type=int, default=2048)
    p.add_argument("--batch-size", type=int, default=64)
    p.add_argument("--learning-rate", "--lr", type=float, default=3e-4, dest="learning_rate")
    p.add_argument("--ent-coef", type=float, default=0.0, help="エントロピー係数（--resume 時も上書きする）")
    p.add_argument("--log-std-init", type=float, default=-1.0, help="行動分布の初期 log 標準偏差（新規学習時のみ。-1.0 で std≈0.37）")
    p.add_argument("--resume", type=Path, default=None, metavar="ZIP", help="学習済み SymmetricPPO（model.zip）から継続学習する")
    p.add_argument("--checkpoint-freq", type=int, default=0, metavar="STEPS", help="STEPS ごとに <save-dir>/checkpoints/model_<steps>.zip を保存（0 で無効）")
    p.add_argument("--num-envs", type=int, default=1, help="並列環境数。環境 i はポート agent-port + i / monitor-port + i へ接続（1 更新 = n_steps × num_envs ステップ）")
    p.add_argument("--spawn-servers", action="store_true", help="num-envs 台の高速 rcssserver3d コンテナを自動起動し、終了時に削除する")
    p.add_argument("--docker-image", default="rcss3d/rcssserver3d:latest", help="--spawn-servers で起動するイメージ")
    add_env_args(p)
    return p


class StepCheckpoint(BaseCallback):
    """`freq` ステップごとに `<save_dir>/model_<num_timesteps>.zip` を保存する。"""

    def __init__(self, freq: int, save_dir: Path) -> None:
        super().__init__()
        self.freq, self.save_dir = freq, save_dir
        self.saved: list[Path] = []
        self._next = 0

    def _on_training_start(self) -> None:
        self._next = (self.model.num_timesteps // self.freq + 1) * self.freq  # 継続学習でも通算ステップの区切りで保存

    def _on_step(self) -> bool:
        if self.model.num_timesteps >= self._next:
            self.save_dir.mkdir(parents=True, exist_ok=True)
            path = self.save_dir / f"model_{self.model.num_timesteps}.zip"
            self.model.save(path)
            self.saved.append(path)
            while self.model.num_timesteps >= self._next:  # 並列環境では 1 ステップで num_envs 進むため区切りを複数跨ぎうる
                self._next += self.freq
        return True


def warn_unused_walk_params(args: argparse.Namespace) -> None:
    """`--walk-params` は ik_walk でしか使わないため、neutral で指定されたら stderr に警告する（挙動は変えない）。"""
    if args.base_mode == "neutral" and args.walk_params is not None:
        print(f"warning: --walk-params {args.walk_params} is ignored because --base-mode is 'neutral'", file=sys.stderr)


def make_env(args: argparse.Namespace) -> Rcss3dWalkEnv:
    config = EnvConfig(
        team=args.team,
        unum=args.unum,
        episode_steps=args.episode_steps,
        command_mode=args.command_mode,
        base_mode=args.base_mode,
        walk_params_path=args.walk_params,
        robot_type=args.robot_type or 0,
    )
    agent = AgentClient(args.host, args.agent_port, args.team, args.unum, args.robot_type)
    monitor = MonitorGateway(args.host, args.monitor_port, args.unum, config.side)
    return Rcss3dWalkEnv(agent, monitor, config)


EnvBuilder = Callable[[argparse.Namespace], gym.Env]


def _make_worker_env(args: argparse.Namespace, rank: int, env_builder: EnvBuilder = make_env) -> gym.Env:
    """`SubprocVecEnv` のワーカー `rank` 用の環境。spawn でも pickle できるようトップレベル関数にしている。"""
    worker_args = copy.copy(args)
    worker_args.agent_port = args.agent_port + rank
    worker_args.monitor_port = args.monitor_port + rank
    return Monitor(env_builder(worker_args))


def make_vec_env(args: argparse.Namespace, env_builder: EnvBuilder = make_env) -> gym.Env | VecEnv:
    """`num_envs == 1` なら単一環境（従来どおり）、2 以上ならポートをずらした `SubprocVecEnv` を返す。"""
    if args.num_envs == 1:
        return Monitor(env_builder(args))
    return SubprocVecEnv([functools.partial(_make_worker_env, args, rank, env_builder) for rank in range(args.num_envs)])


def train(args: argparse.Namespace, env: gym.Env | VecEnv) -> dict[str, Path]:
    """`env` で学習し、モデル（と任意で ONNX）を `save_dir` へ保存して出力パスを返す。

    `--resume` 時は保存済みモデルのハイパーパラメータ（n_steps・batch_size・学習率など）を引き継ぎ、
    `ent_coef` と対称性の設定だけを CLI の値で上書きして、通算ステップ数を継続したまま学習する。
    """
    if args.resume is not None:
        model = SymmetricPPO.load(args.resume, env=env, device="cpu", custom_objects={"ent_coef": args.ent_coef})
        model.symmetry_weight, model.symmetry_epochs = args.symmetry_weight, args.symmetry_epochs
    else:
        model = SymmetricPPO(
            "MlpPolicy",
            env,
            symmetry_weight=args.symmetry_weight,
            symmetry_epochs=args.symmetry_epochs,
            n_steps=args.n_steps,
            batch_size=args.batch_size,
            learning_rate=args.learning_rate,
            ent_coef=args.ent_coef,
            policy_kwargs={"log_std_init": args.log_std_init},
            seed=args.seed,
            device="cpu",
            verbose=1,
        )
    callback = StepCheckpoint(args.checkpoint_freq, args.save_dir / "checkpoints") if args.checkpoint_freq > 0 else None
    model.learn(total_timesteps=args.total_timesteps, callback=callback, reset_num_timesteps=args.resume is None)
    args.save_dir.mkdir(parents=True, exist_ok=True)
    outputs = {"model": args.save_dir / "model.zip"}
    model.save(outputs["model"])
    if args.export_onnx is not None:
        onnx_path = Path(args.export_onnx) if args.export_onnx else args.save_dir / "walk_policy.onnx"
        outputs["onnx"] = export_policy(model, onnx_path, base_mode=args.base_mode)
    return outputs


def main(
    argv: list[str] | None = None,
    env_factory: EnvBuilder = make_env,
    pool_factory: Callable[..., FastServerPool] = FastServerPool,
) -> int:
    args = build_parser().parse_args(argv)
    if args.num_envs < 1:
        print(f"--num-envs must be >= 1 (got {args.num_envs})", file=sys.stderr)
        return 2
    warn_unused_walk_params(args)
    try:
        with contextlib.ExitStack() as stack:
            if args.spawn_servers:
                stack.enter_context(pool_factory(args.num_envs, args.agent_port, args.monitor_port, host=args.host, image=args.docker_image))
            vec_env = make_vec_env(args, env_factory)
            try:
                outputs = train(args, vec_env)
            finally:
                vec_env.close()
    except (ConnectionError, TimeoutError, OSError, EOFError) as exc:  # EOFError: SubprocVecEnv のワーカーが接続失敗で終了した場合
        print(f"Server connection error: {exc}", file=sys.stderr)
        return 1
    except subprocess.CalledProcessError as exc:  # --spawn-servers の docker 起動失敗
        print(f"Failed to start server containers: {' '.join(exc.cmd)}: {(exc.stderr or '').strip()}", file=sys.stderr)
        return 1
    for name, path in outputs.items():
        print(f"Saved {name}: {path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
