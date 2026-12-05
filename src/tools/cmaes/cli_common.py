"""`run_cmaes` / `reeval_cmaes` 共通の CLI 引数と、評価器（並列サーバー含む）の組み立て。"""

from __future__ import annotations

import argparse
import contextlib
from pathlib import Path
from typing import Callable, Iterator

from rl.server_pool import FastServerPool

from .episodes import MonitorEpisodeRunner, default_agent_command
from .evaluators import create_evaluator
from .parallel import EvaluatorPool, RecoveringRunner
from .start import StartNoise

REPO_ROOT = Path(__file__).resolve().parents[3]
DEFAULT_EPISODE_RETRIES = 2


def add_episode_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--episode-sec", type=float, default=15.0, help="1 エピソードのシミュレーション時間(s)")
    p.add_argument("--start-noise-xy", type=float, default=0.0,
                   help="試行ごとに選手の初期位置 x・y へ加える一様乱数の幅(m)（0 で無効）")
    p.add_argument("--start-noise-yaw", type=float, default=0.0,
                   help="試行ごとに選手の初期の向きへ加える一様乱数の幅(deg)（0 で無効）")
    p.add_argument("--team", default="CMAES")
    p.add_argument("--unum", type=int, default=2)
    p.add_argument("--type", type=int, default=None, dest="robot_type", choices=range(5), help="NAO 異種タイプ 0-4")
    p.add_argument("--agent-cmd", nargs="+", default=None, help="エージェント起動コマンド（既定: ビルド済み DLL を dotnet で実行）")


def add_server_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--host", default="localhost")
    p.add_argument("--agent-port", type=int, default=3100, help="--servers 0 のとき接続する既存サーバーのエージェントポート")
    p.add_argument("--monitor-port", type=int, default=3200, help="--servers 0 のとき接続する既存サーバーのモニターポート")
    p.add_argument("--servers", type=int, default=0,
                   help="高速モードの rcssserver3d コンテナを N 台起動して並列に評価する（0: 起動済みの 1 台を使う）")
    p.add_argument("--base-agent-port", type=int, default=3110, help="--servers のコンテナ i のエージェントポートは base + i")
    p.add_argument("--base-monitor-port", type=int, default=3210, help="--servers のコンテナ i のモニターポートは base + i")
    p.add_argument("--docker-image", default="rcss3d/rcssserver3d:latest", help="--servers で起動するイメージ")
    p.add_argument("--episode-retries", type=int, default=None,
                   help=f"--servers 使用時、試行が失敗したらコンテナを作り直してやり直す回数（既定 {DEFAULT_EPISODE_RETRIES}）")


def validate_args(args: argparse.Namespace) -> None:
    if args.servers < 0:
        raise ValueError("--servers must be >= 0")
    if args.episode_retries is not None:
        if args.servers == 0:
            raise ValueError("--episode-retries requires --servers")
        if args.episode_retries < 1:
            raise ValueError("--episode-retries must be >= 1")
    StartNoise(args.start_noise_xy, args.start_noise_yaw)


@contextlib.contextmanager
def open_pool(
    args: argparse.Namespace,
    task: str,
    episodes: int,
    log: Callable[[str], None] = print,
    pool_factory: Callable[..., FastServerPool] = FastServerPool,
) -> Iterator[EvaluatorPool]:
    """引数どおりの評価器プールを作る。`--servers N` ならコンテナを起動し、終了時（例外・SIGINT 含む）に削除する。"""
    noise = StartNoise(args.start_noise_xy, args.start_noise_yaw)
    agent_cmd = args.agent_cmd or default_agent_command(REPO_ROOT)

    def runner(host: str, agent_port: int, monitor_port: int) -> MonitorEpisodeRunner:
        return MonitorEpisodeRunner(host=host, agent_port=agent_port, monitor_port=monitor_port, team=args.team,
                                    unum=args.unum, agent_command=agent_cmd, robot_type=args.robot_type)

    def evaluator(episode_runner):
        return create_evaluator(task, episode_runner, args.episode_sec, episodes=episodes, start_noise=noise)

    if args.servers == 0:
        yield EvaluatorPool([evaluator(runner(args.host, args.agent_port, args.monitor_port))])
        return
    servers = pool_factory(args.servers, base_agent_port=args.base_agent_port, base_monitor_port=args.base_monitor_port,
                           image=args.docker_image, name_prefix="rcss3d-cmaes")
    retries = args.episode_retries if args.episode_retries is not None else DEFAULT_EPISODE_RETRIES
    with servers:
        evaluators = []
        for index, (agent_port, monitor_port) in enumerate(servers.endpoints):
            inner = runner(servers.host, agent_port, monitor_port)
            recovering = RecoveringRunner(inner, lambda i=index: servers.restart(i), retries, log, name=f"#{index}")
            evaluators.append(evaluator(recovering))
        log(f"[servers] {args.servers} containers: {', '.join(servers.container_names)}")
        yield EvaluatorPool(evaluators)
