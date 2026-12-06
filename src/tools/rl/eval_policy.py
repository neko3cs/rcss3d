"""学習済み歩行方策（`.onnx` または SymmetricPPO の `.zip`）を `Rcss3dWalkEnv` 上で評価する CLI。

    uv run --project src/tools --group rl python src/tools/rl/eval_policy.py --policy runs/rl/ppo/walk_policy.onnx --episodes 5 --command 1 0 0

事前に `make server-fast` でサーバーを起動しておく。エピソードごとに直立時間（s）・前進距離（m、開始時の向き基準）・
最大横ブレ（m）・転倒の有無・累積報酬を測り、平均などの集計を表と JSON で出力する。
`--base-mode` を省略した `.onnx` は、モデルの `metadata_props` の `base_mode`（neutral / ik_walk）で環境を自動設定する。
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Callable, Protocol, Sequence

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import gymnasium as gym
import numpy as np

from rl.spec import CONTROL_PERIOD
from rl.train_ppo import add_env_args, make_env, warn_unused_walk_params


class Policy(Protocol):
    def __call__(self, obs: np.ndarray) -> np.ndarray: ...


def load_policy(path: Path) -> Policy:
    """`.onnx` は onnxruntime、`.zip` は SymmetricPPO の決定的行動で推論する関数を返す。"""
    if path.suffix == ".onnx":
        import onnxruntime as ort

        session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
        return lambda obs: session.run(["action"], {"obs": np.asarray(obs, dtype=np.float32)[None, :]})[0][0]
    if path.suffix == ".zip":
        from rl.symmetry import SymmetricPPO

        model = SymmetricPPO.load(path, device="cpu")
        return lambda obs: model.predict(obs, deterministic=True)[0]
    raise ValueError(f"unsupported policy file (expected .onnx or .zip): {path}")


def resolve_base_mode(path: Path) -> str:
    """`.onnx` は `metadata_props` の `base_mode`、それ以外（`.zip`・未作成のファイル）は `"neutral"`。"""
    if path.suffix == ".onnx" and path.is_file():
        from rl.export_onnx import read_base_mode

        return read_base_mode(path)
    return "neutral"


@dataclass(frozen=True)
class EpisodeResult:
    upright_time: float  # s（転倒までの時間、転倒しなければエピソード長）
    forward_distance: float  # m（開始時の向きへの変位）
    max_lateral: float  # m（開始時の向きに対する横方向変位の絶対値の最大）
    fell: bool
    reward: float


def _displacement(start: Sequence[float], yaw_deg: float, pos: Sequence[float]) -> tuple[float, float]:
    yaw = math.radians(yaw_deg)
    dx, dy = pos[0] - start[0], pos[1] - start[1]
    return math.cos(yaw) * dx + math.sin(yaw) * dy, -math.sin(yaw) * dx + math.cos(yaw) * dy


def run_episode(env: gym.Env, policy: Policy, seed: int | None = None, command: Sequence[float] | None = None) -> EpisodeResult:
    options = None if command is None else {"command": list(command)}
    obs, info = env.reset(seed=seed, options=options)
    start, start_yaw = info["torso_pos"], info["yaw_deg"]
    total, steps, fell, forward, max_lateral = 0.0, 0, False, 0.0, 0.0
    while True:
        obs, reward, terminated, truncated, info = env.step(policy(obs))
        total += reward
        steps += 1
        forward, lateral = _displacement(start, start_yaw, info["torso_pos"])
        max_lateral = max(max_lateral, abs(lateral))
        if terminated or truncated:
            fell = bool(info.get("fell", terminated))
            break
    return EpisodeResult(steps * CONTROL_PERIOD, forward, max_lateral, fell, total)


def summarize(results: Sequence[EpisodeResult]) -> dict:
    """エピソード結果の集計（平均直立時間・平均前進距離・最大横ブレ・転倒回数・平均報酬）。"""
    if not results:
        raise ValueError("no episodes")
    return {
        "episodes": len(results),
        "mean_upright_time": float(np.mean([r.upright_time for r in results])),
        "mean_forward_distance": float(np.mean([r.forward_distance for r in results])),
        "max_lateral": float(max(r.max_lateral for r in results)),
        "falls": sum(r.fell for r in results),
        "mean_reward": float(np.mean([r.reward for r in results])),
    }


def format_table(results: Sequence[EpisodeResult], summary: dict) -> str:
    lines = ["| # | 直立時間 (s) | 前進 (m) | 最大横ブレ (m) | 転倒 | 報酬 |", "| --- | --- | --- | --- | --- | --- |"]
    for i, r in enumerate(results, 1):
        lines.append(f"| {i} | {r.upright_time:.2f} | {r.forward_distance:.2f} | {r.max_lateral:.2f} | {'yes' if r.fell else 'no'} | {r.reward:.1f} |")
    s = summary
    lines.append(
        f"| 平均 | {s['mean_upright_time']:.2f} | {s['mean_forward_distance']:.2f} | {s['max_lateral']:.2f} (最大) "
        f"| {s['falls']}/{s['episodes']} | {s['mean_reward']:.1f} |"
    )
    return "\n".join(lines)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--policy", type=Path, required=True, help=".onnx または SymmetricPPO の .zip")
    p.add_argument("--episodes", type=int, default=5)
    p.add_argument("--seed", type=int, default=0)
    p.add_argument("--command", type=float, nargs=3, default=None, metavar=("FWD", "SIDE", "TURN"), help="固定の速度指令（省略時は --command-mode で生成）")
    p.add_argument("--json", type=Path, default=None, dest="json_out", metavar="PATH", help="集計とエピソード結果を JSON で保存")
    add_env_args(p)
    # episode_steps=750: 15 秒（docs/learning/ppo-onnx.md §4 の C# 側評価と同じ長さ）。base_mode=None: .onnx のメタデータから自動判別（.zip は neutral）
    p.set_defaults(episode_steps=750, base_mode=None)
    return p


def main(
    argv: list[str] | None = None,
    env_factory: Callable[[argparse.Namespace], gym.Env] = make_env,
    policy_loader: Callable[[Path], Policy] = load_policy,
) -> int:
    args = build_parser().parse_args(argv)
    if args.episodes < 1:
        print("error: --episodes must be >= 1", file=sys.stderr)
        return 2
    if args.base_mode is None:
        args.base_mode = resolve_base_mode(args.policy)
    warn_unused_walk_params(args)
    policy = policy_loader(args.policy)
    env = env_factory(args)
    try:
        results = [run_episode(env, policy, seed=args.seed + i, command=args.command) for i in range(args.episodes)]
    except (ConnectionError, TimeoutError, OSError) as exc:
        print(f"Server connection error: {exc}", file=sys.stderr)
        return 1
    finally:
        env.close()
    summary = summarize(results)
    report = {"policy": str(args.policy), "base_mode": args.base_mode, "command": args.command, "summary": summary, "episodes": [asdict(r) for r in results]}
    print(format_table(results, summary))
    print(json.dumps(report, ensure_ascii=False))
    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
