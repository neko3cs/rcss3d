"""試合実行ランナー: 2 チームの .NET エージェントを rcssserver3d（＋ビルトイン FatProxy）で対戦させ、メトリクスを返す。"""

from __future__ import annotations

import contextlib
import math
import shlex
import subprocess
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Iterator, Mapping, Protocol

from cmaes.episodes import default_agent_command
from monitor import MonitorClient, MonitorTracker

from .evaluator import MatchMetrics, metrics_from_ball_samples
from .fat_proxy import FatProxyBridge
from .space import TACTICS_SPACE

REPO_ROOT = Path(__file__).resolve().parents[3]
PROXY_MODES = ("builtin", "direct")
BALL_CENTER = (0.0, 0.0, 0.042)
# 少人数チームで前線・中盤・GK がバランスよく揃う背番号順（11 人時は 1〜11 全員）
PLAYER_UNUM_PRIORITY = (10, 7, 1, 9, 11, 6, 8, 2, 3, 4, 5)
KICKOFF_SETTLE_S = 0.5  # KickOff_Left から PlayOn へ移るまでのシミュレーション時間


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
        if not math.isfinite(self.match_duration_s) or self.match_duration_s <= 0:
            raise ValueError("match_duration_s must be finite and positive")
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
                if client.tracker.agents():
                    raise RuntimeError("server already has connected agents; use a dedicated server")
                if client.tracker.team_left not in (None, "", cfg.left_team) or client.tracker.team_right not in (
                    None, "", cfg.right_team,
                ):
                    raise RuntimeError("server has different team names; restart it before running tactics")
                with send_lock:
                    client.set_play_mode("BeforeKickOff")
                    client.set_ball(BALL_CENTER)
                unums = PLAYER_UNUM_PRIORITY[: cfg.players_per_team]
                # 最初に登録されたチームが左になる。新規サーバーでは左の先頭選手を先に登録する。
                if client.tracker.team_left != cfg.left_team:
                    procs.append(self._spawn(self.build_command(cfg.left_team, unums[0], paths["left"], port)))
                    client.wait_until(lambda tracker: tracker.team_left == cfg.left_team, cfg.connect_timeout)
                    left_unums = unums[1:]
                else:
                    left_unums = unums
                for unum in left_unums:
                    procs.append(self._spawn(self.build_command(cfg.left_team, unum, paths["left"], port)))
                for unum in unums:
                    procs.append(self._spawn(self.build_command(cfg.right_team, unum, paths["right"], port)))
                expected = {(side, unum) for side in ("Left", "Right") for unum in unums}
                deadline = time.monotonic() + cfg.connect_timeout
                while True:
                    if any(proc.poll() is not None for proc in procs):
                        raise RuntimeError("an agent exited before the tactics match started")
                    tracker = client.tracker
                    connected = {(player.team, player.unum) for player in tracker.agents()}
                    if connected == expected:
                        if (tracker.team_left, tracker.team_right) != (cfg.left_team, cfg.right_team):
                            raise RuntimeError(
                                f"unexpected team sides: {tracker.team_left!r}/{tracker.team_right!r}; restart the server"
                            )
                        break
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        raise TimeoutError(
                            f"tactics lineup not ready: teams={tracker.team_left!r}/{tracker.team_right!r}, "
                            f"connected={sorted(connected)}, expected={sorted(expected)}"
                        )
                    try:
                        tracker = client.poll(min(cfg.poll_timeout, remaining))
                    except TimeoutError:
                        continue
                    if bridge is not None:
                        bridge.update_from_tracker(tracker)
                metrics = self._play(client, bridge, send_lock)
                if any(proc.poll() is not None for proc in procs):
                    raise RuntimeError("an agent exited during the tactics match")
            finally:
                for proc in procs:
                    self._stop_agent(proc)
                if bridge is not None:  # サーバー側への TCP 接続を先に閉じ、選手の除去を即座に反映させる
                    bridge.close()
            client.wait_until(lambda tracker: not tracker.agents(), 10.0)
            return metrics

    # ---- 進行 -----------------------------------------------------------------------
    def _simulation_frames(
        self, client: MonitorClient, bridge: FatProxyBridge | None,
    ) -> Iterator[tuple[float, MonitorTracker]]:
        last_time = client.tracker.time
        deadline = time.monotonic() + self.config.poll_timeout
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError("simulation clock stopped advancing")
            tracker = client.poll(remaining)
            if bridge is not None:
                bridge.update_from_tracker(tracker)
            now = tracker.time
            if now is not None and (last_time is None or now > last_time):
                last_time = now
                deadline = time.monotonic() + self.config.poll_timeout
                yield now, tracker

    def _wait_sim(self, client: MonitorClient, bridge: FatProxyBridge | None, seconds: float) -> None:
        frames = self._simulation_frames(client, bridge)
        start, _ = next(frames)
        for now, _ in frames:
            if now - start >= seconds:
                return

    def _play(self, client: MonitorClient, bridge: FatProxyBridge | None, send_lock) -> MatchMetrics:
        cfg = self.config
        with send_lock:
            client.set_ball(BALL_CENTER)
            client.set_play_mode("KickOff_Left")
        self._wait_sim(client, bridge, KICKOFF_SETTLE_S)
        with send_lock:
            client.set_play_mode("PlayOn")
        tracker = client.tracker
        t0 = tracker.time or 0.0
        score0 = (tracker.score_left or 0, tracker.score_right or 0)
        ball_xy: list[tuple[float, float]] = []
        goal_handled = False
        for now, tracker in self._simulation_frames(client, bridge):
            if tracker.play_mode == "GameOver":
                raise RuntimeError("server entered GameOver before the match finished; restart it in fast mode")
            ball = tracker.ball_position()
            if ball is not None:
                ball_xy.append((ball[0], ball[1]))
            if now - t0 >= cfg.match_duration_s:
                break
            if tracker.play_mode in ("Goal_Left", "Goal_Right"):
                if not goal_handled:
                    goal_handled = True
                    kickoff = "KickOff_Right" if tracker.play_mode == "Goal_Left" else "KickOff_Left"
                    self._restart(client, bridge, send_lock, kickoff)
            else:
                goal_handled = False
        if not ball_xy:
            raise RuntimeError("no ball samples collected for the match")
        return metrics_from_ball_samples(
            ball_xy,
            (tracker.score_left or 0) - score0[0],
            (tracker.score_right or 0) - score0[1],
            (tracker.time or t0) - t0,
        )

    def _restart(self, client: MonitorClient, bridge: FatProxyBridge | None, send_lock, kickoff: str) -> None:
        """ゴール後は失点側のキックオフで再開する。"""
        with send_lock:
            client.set_play_mode("BeforeKickOff")
        # BeforeKickOff 中は試合時計が止まるため、時刻差ではなくモードの反映を待つ。
        client.wait_until(lambda tracker: tracker.play_mode == "BeforeKickOff", self.config.poll_timeout)
        with send_lock:
            client.set_ball(BALL_CENTER)
            client.set_play_mode(kickoff)
        self._wait_sim(client, bridge, KICKOFF_SETTLE_S)
        with send_lock:
            client.set_play_mode("PlayOn")

    # ---- 後始末 ---------------------------------------------------------------------
    @staticmethod
    def _stop_agent(proc: subprocess.Popen) -> None:
        if proc.poll() is not None:
            return
        proc.terminate()
        try:
            proc.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=5.0)


class RecoveringMatchRunner:
    """試合が失敗したらサーバーを再起動して同じ試合をやり直す。

    rcssserver3d は選手の切断時に反則判定（`SoccerRuleAspect::AnalyseChargingFouls`）で segfault することがあり、
    長時間の最適化ではまれに落ちる。失敗した試合の途中経過は使わず、再起動後に最初からやり直す。
    """

    def __init__(
        self,
        inner: MatchRunner,
        restart_server: Callable[[], None],
        max_retries: int = 2,
        log: Callable[[str], None] = print,
    ) -> None:
        if max_retries < 1:
            raise ValueError("max_retries must be >= 1")
        self.inner = inner
        self.restart_server = restart_server
        self.max_retries = max_retries
        self.log = log
        self.restarts = 0

    def run_match(self, left_params: Mapping[str, float], right_params: Mapping[str, float]) -> MatchMetrics:
        # ConnectionError / TimeoutError は OSError の派生。再起動の失敗もやり直し 1 回分として数える。
        error: Exception | None = None
        for attempt in range(self.max_retries + 1):
            if attempt:
                self.restarts += 1
                self.log(f"[recover] restarting server ({attempt}/{self.max_retries})")
                try:
                    self.restart_server()
                except (OSError, RuntimeError) as exc:
                    self.log(f"[recover] server restart failed: {exc}")
                    error = exc
                    continue
            try:
                return self.inner.run_match(left_params, right_params)
            except (OSError, RuntimeError) as exc:
                self.log(f"[recover] match failed: {exc}")
                error = exc
        assert error is not None
        raise error


def monitor_ready(host: str, port: int, timeout: float = 5.0) -> bool:
    """モニターポートからシーンを受信できれば True。

    Docker の公開ポートはサーバー起動前でも TCP 接続だけは成功することがあるため、メッセージの受信まで確認する。
    """
    try:
        with MonitorClient(host, port) as client:
            client.wait_for_scene(timeout)
        return True
    except (OSError, RuntimeError):
        return False


def command_server_restarter(
    cmd: list[str], host: str, port: int, timeout: float = 90.0,
    run: Callable[..., object] = subprocess.run,
    ready: Callable[[str, int], bool] = monitor_ready,
    sleep: Callable[[float], None] = time.sleep,
) -> Callable[[], None]:
    """`cmd` でサーバーを作り直し、モニターがシーンを送ってくるまで待つ関数を返す。"""

    def restart() -> None:
        try:
            run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except subprocess.CalledProcessError as exc:  # SubprocessError は OSError / RuntimeError ではない
            raise RuntimeError(f"server restart command failed with exit code {exc.returncode}: {shlex.join(cmd)}") from exc
        deadline = time.monotonic() + timeout
        while not ready(host, port):
            if time.monotonic() >= deadline:
                raise TimeoutError(f"server on {host}:{port} did not become ready after restart")
            sleep(1.0)

    return restart
