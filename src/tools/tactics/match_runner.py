"""試合実行ランナー: 2 チームの .NET エージェントを rcssserver3d（＋ビルトイン FatProxy）で対戦させ、メトリクスを返す。"""

from __future__ import annotations

import contextlib
import subprocess
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Mapping, Protocol, Sequence

from cmaes.episodes import default_agent_command
from monitor import MonitorClient

from .evaluator import MatchMetrics, metrics_from_ball_samples
from .fat_proxy import FatProxyBridge
from .space import TACTICS_SPACE

REPO_ROOT = Path(__file__).resolve().parents[3]
PROXY_MODES = ("builtin", "direct")
BALL_CENTER = (0.0, 0.0, 0.042)
# 少人数チームで前線・中盤・GK がバランスよく揃う背番号順（11 人時は 1〜11 全員）
PLAYER_UNUM_PRIORITY = (10, 7, 1, 9, 11, 6, 8, 2, 3, 4, 5)
KICKOFF_SETTLE_S = 0.5  # KickOff_Left から PlayOn へ移るまでのシミュレーション時間
RESET_SETTLE_S = 1.0  # ゴール後 BeforeKickOff で選手が配置し直すシミュレーション時間


@dataclass(frozen=True)
class MatchConfig:
    players_per_team: int = 3
    match_duration_s: float = 45.0  # シミュレーション時間
    fat_proxy: bool = True
    proxy_mode: str = "builtin"  # builtin: FatProxyBridge を自動起動 / direct: 既存の外部プロキシ（agent_port）へ直結
    left_team: str = "TacticsLeft"
    right_team: str = "TacticsRight"
    host: str = "127.0.0.1"
    agent_port: int = 3100
    monitor_port: int = 3200
    agent_cmd: list[str] | None = None
    connect_timeout: float = 60.0
    poll_timeout: float = 5.0

    def __post_init__(self) -> None:
        if not 1 <= self.players_per_team <= 11:
            raise ValueError("players_per_team must be between 1 and 11")
        if self.match_duration_s <= 0:
            raise ValueError("match_duration_s must be positive")
        if self.proxy_mode not in PROXY_MODES:
            raise ValueError(f"proxy_mode must be one of {PROXY_MODES}")
        if self.left_team == self.right_team:
            raise ValueError("left_team and right_team must differ")


class MatchRunner(Protocol):
    def run_match(self, left_params: Mapping[str, float], right_params: Mapping[str, float]) -> MatchMetrics:
        """左チーム視点のメトリクスを返す。"""
        ...


class ServerMatchRunner:
    def __init__(
        self,
        config: MatchConfig = MatchConfig(),
        spawn: Callable[[list[str]], subprocess.Popen] | None = None,
        client_factory: Callable[[], MonitorClient] | None = None,
    ) -> None:
        self.config = config
        self._spawn = spawn or (lambda cmd: subprocess.Popen(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))
        self._client_factory = client_factory or (lambda: MonitorClient(config.host, config.monitor_port))

    def build_command(self, team: str, unum: int, params_path: Path, port: int) -> list[str]:
        cfg = self.config
        base = cfg.agent_cmd if cfg.agent_cmd else default_agent_command(REPO_ROOT)
        cmd = [*base, "--host", cfg.host, "--port", str(port), "--team", team, "--unum", str(unum),
               "--no-draw", "--soccer", "--tactics-params", str(params_path)]
        if cfg.fat_proxy:
            cmd.append("--fat-proxy")
        return cmd

    def run_match(self, left_params: Mapping[str, float], right_params: Mapping[str, float]) -> MatchMetrics:
        cfg = self.config
        procs: list[subprocess.Popen] = []
        with tempfile.TemporaryDirectory(prefix="rcss3d-tactics-") as tmp, contextlib.ExitStack() as stack:
            paths = {}
            for side, params in (("left", left_params), ("right", right_params)):
                paths[side] = Path(tmp) / f"{side}.json"
                TACTICS_SPACE.save_params(paths[side], params)
            client = stack.enter_context(self._client_factory())
            bridge: FatProxyBridge | None = None
            port = cfg.agent_port
            if cfg.fat_proxy and cfg.proxy_mode == "builtin":
                bridge = stack.enter_context(FatProxyBridge(
                    cfg.host, cfg.agent_port, client, left_team=cfg.left_team, right_team=cfg.right_team))
                port = bridge.port
            send_lock = bridge.send_lock if bridge else contextlib.nullcontext()
            try:
                client.wait_for_scene(cfg.connect_timeout)
                with send_lock:
                    client.set_play_mode("BeforeKickOff")
                    client.set_ball(BALL_CENTER)
                unums = PLAYER_UNUM_PRIORITY[: cfg.players_per_team]
                for team, key in ((cfg.left_team, "left"), (cfg.right_team, "right")):
                    for unum in unums:
                        procs.append(self._spawn(self.build_command(team, unum, paths[key], port)))
                return self._play(client, bridge, send_lock)
            finally:
                for proc in procs:
                    self._stop_agent(proc)
                if bridge is not None:  # サーバー側への TCP 接続を先に閉じ、選手の除去を即座に反映させる
                    bridge.close()
                self._wait_agents_gone(client)

    # ---- 進行 -----------------------------------------------------------------------
    def _sync(self, client: MonitorClient, bridge: FatProxyBridge | None):
        tracker = client.poll(self.config.poll_timeout)
        if bridge is not None:
            bridge.update_from_tracker(tracker)
        return tracker

    def _wait_sim(self, client, bridge, seconds: float) -> None:
        start = self._sync(client, bridge).time or 0.0
        while (self._sync(client, bridge).time or 0.0) - start < seconds:
            pass

    def _play(self, client: MonitorClient, bridge: FatProxyBridge | None, send_lock) -> MatchMetrics:
        cfg = self.config
        expected = cfg.players_per_team * 2
        deadline = time.monotonic() + cfg.connect_timeout
        while len(client.tracker.agents()) < expected:  # BeforeKickOff で全選手の接続を待つ
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError(f"only {len(client.tracker.agents())}/{expected} agents connected")
            try:
                tracker = client.poll(min(cfg.poll_timeout, remaining))
                if bridge is not None:
                    bridge.update_from_tracker(tracker)
            except TimeoutError:
                continue
        with send_lock:
            client.set_play_mode("KickOff_Left")
        self._wait_sim(client, bridge, KICKOFF_SETTLE_S)
        with send_lock:
            client.set_play_mode("PlayOn")
        tracker = client.tracker
        t0 = tracker.time or 0.0
        score0 = (tracker.score_left or 0, tracker.score_right or 0)
        ball_xy: list[tuple[float, float]] = []
        goal_handled = False
        while True:
            try:
                tracker = self._sync(client, bridge)
            except TimeoutError:
                break  # サーバーが進まない場合はここまでで評価する
            now = tracker.time
            if now is None:
                continue
            if now - t0 >= cfg.match_duration_s:
                break
            ball = tracker.ball_position()
            if ball is not None:
                ball_xy.append((ball[0], ball[1]))
            if tracker.play_mode in ("Goal_Left", "Goal_Right"):
                if not goal_handled:
                    goal_handled = True
                    self._restart(client, bridge, send_lock)
            else:
                goal_handled = False
        tracker = client.tracker
        return metrics_from_ball_samples(
            ball_xy,
            (tracker.score_left or 0) - score0[0],
            (tracker.score_right or 0) - score0[1],
            (tracker.time or t0) - t0,
        )

    def _restart(self, client, bridge, send_lock) -> None:
        """ゴール後: BeforeKickOff → ボール中央 → PlayOn。"""
        with send_lock:
            client.set_play_mode("BeforeKickOff")
            client.set_ball(BALL_CENTER)
        self._wait_sim(client, bridge, RESET_SETTLE_S)
        with send_lock:
            client.set_ball(BALL_CENTER)
            client.set_play_mode("PlayOn")

    # ---- 後始末 ---------------------------------------------------------------------
    @staticmethod
    def _stop_agent(proc: subprocess.Popen) -> None:
        proc.terminate()
        try:
            proc.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=5.0)

    @staticmethod
    def _wait_agents_gone(client: MonitorClient) -> None:
        """次の試合で同じチーム名・背番号を再登録できるよう、サーバーが選手を取り除くまで少し待つ。"""
        deadline = time.monotonic() + 10.0
        while time.monotonic() < deadline and client.tracker.agents():
            try:
                client.poll(0.5)
            except TimeoutError:
                continue
            except (ConnectionError, RuntimeError):
                break
