"""並列学習用に高速モードの `rcssserver3d` Docker コンテナを複数起動・停止する。

コンテナ `i` はエージェントポート `base_agent_port + i`・モニターポート `base_monitor_port + i` をホストへ公開し、
`src/server/rcssserver3d-fast.rb` を既定スクリプトへ差し替えて同期・非リアルタイムで動かす（`make server-fast` と同じ構成）。
"""

from __future__ import annotations

import socket
import subprocess
import time
from pathlib import Path
from typing import Callable, Sequence

REPO_ROOT = Path(__file__).resolve().parents[3]
DEFAULT_FAST_SCRIPT = REPO_ROOT / "src" / "server" / "rcssserver3d-fast.rb"
SERVER_SCRIPT_IN_CONTAINER = "/usr/local/share/rcssserver3d/rcssserver3d.rb"

Runner = Callable[[list[str]], subprocess.CompletedProcess]
Waiter = Callable[[str, int, float], None]


def _run(cmd: list[str]) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, check=True, capture_output=True, text=True)


def wait_for_port(host: str, port: int, timeout: float) -> None:
    """`host:port` へ TCP 接続できるまでリトライする（接続できたら即座に閉じる）。"""
    deadline = time.monotonic() + timeout
    while True:
        try:
            with socket.create_connection((host, port), timeout=1.0):
                return
        except OSError as exc:
            if time.monotonic() >= deadline:
                raise TimeoutError(f"{host}:{port} did not accept connections within {timeout:.0f}s") from exc
            time.sleep(0.5)


class FastServerPool:
    """`count` 台の高速モード `rcssserver3d` コンテナ。`with` で使うと終了時（例外・SIGINT 含む）に必ず削除する。"""

    def __init__(
        self,
        count: int,
        base_agent_port: int = 3100,
        base_monitor_port: int = 3200,
        host: str = "127.0.0.1",
        image: str = "rcss3d/rcssserver3d:latest",
        fast_script: Path = DEFAULT_FAST_SCRIPT,
        name_prefix: str = "rcss3d-rl",
        docker_cmd: Sequence[str] = ("docker",),
        startup_timeout: float = 30.0,
        runner: Runner | None = None,
        waiter: Waiter | None = None,
    ) -> None:
        if count < 1:
            raise ValueError(f"count must be >= 1 (got {count})")
        self.count = count
        self.base_agent_port, self.base_monitor_port = base_agent_port, base_monitor_port
        self.host, self.image, self.fast_script = host, image, Path(fast_script)
        self.name_prefix, self.docker_cmd = name_prefix, tuple(docker_cmd)
        self.startup_timeout = startup_timeout
        self._runner = runner or _run
        self._waiter = waiter or wait_for_port
        self._started: list[str] = []

    @property
    def endpoints(self) -> list[tuple[int, int]]:
        """各コンテナの `(agent_port, monitor_port)`。"""
        return [(self.base_agent_port + i, self.base_monitor_port + i) for i in range(self.count)]

    @property
    def container_names(self) -> list[str]:
        return [self._name(i) for i in range(self.count)]

    def _name(self, index: int) -> str:
        return f"{self.name_prefix}-{index}"

    def build_run_command(self, index: int) -> list[str]:
        agent_port, monitor_port = self.endpoints[index]
        return [
            *self.docker_cmd, "run", "--rm", "-d",
            "--name", self._name(index),
            "-p", f"{agent_port}:3100",
            "-p", f"{monitor_port}:3200",
            "-v", f"{self.fast_script.resolve()}:{SERVER_SCRIPT_IN_CONTAINER}:ro",
            self.image,
        ]  # fmt: skip

    def _remove(self, name: str) -> None:
        try:
            self._runner([*self.docker_cmd, "rm", "-f", name])
        except Exception:  # noqa: BLE001 - 後始末は失敗しても残りを処理し続ける
            pass

    def start(self) -> FastServerPool:
        """全コンテナを起動し、全ポートが接続可能になるまで待つ。途中で失敗したら起動済みを削除して再送出する。"""
        if not self.fast_script.exists():
            raise FileNotFoundError(f"Fast-mode server script not found: {self.fast_script}")
        try:
            for index in range(self.count):
                name = self._name(index)
                self._remove(name)  # 前回の異常終了で残った同名コンテナを掃除する
                self._runner(self.build_run_command(index))
                self._started.append(name)
            for agent_port, monitor_port in self.endpoints:
                self._waiter(self.host, agent_port, self.startup_timeout)
                self._waiter(self.host, monitor_port, self.startup_timeout)
        except BaseException:
            self.close()
            raise
        return self

    def restart(self, index: int) -> None:
        """コンテナ `index` を作り直してポートが接続可能になるまで待つ（`--rm` のため落ちたコンテナは残らない）。

        `docker` の失敗は `RuntimeError` にする（呼び出し側は OSError / RuntimeError だけを扱えばよい）。
        """
        if not 0 <= index < self.count:
            raise IndexError(f"server index {index} out of range (count {self.count})")
        name = self._name(index)
        self._remove(name)
        try:
            self._runner(self.build_run_command(index))
        except subprocess.CalledProcessError as exc:
            raise RuntimeError(f"failed to start {name}: exit code {exc.returncode}") from exc
        if name not in self._started:
            self._started.append(name)
        agent_port, monitor_port = self.endpoints[index]
        self._waiter(self.host, agent_port, self.startup_timeout)
        self._waiter(self.host, monitor_port, self.startup_timeout)

    def close(self) -> None:
        """起動した全コンテナを `docker rm -f` する（冪等）。"""
        started, self._started = self._started, []
        for name in started:
            self._remove(name)

    def __enter__(self) -> FastServerPool:
        return self.start()

    def __exit__(self, *exc_info: object) -> None:
        self.close()
