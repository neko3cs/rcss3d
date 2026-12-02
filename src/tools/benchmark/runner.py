"""自動ベンチマーク試合ランナー（キックオフ・前後半進行・ゴール後再開・サイド入れ替え）。"""

from __future__ import annotations

import os
import signal
import subprocess
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Protocol

from monitor import MonitorClient

from .metrics import BenchmarkReport, MatchResult, MatchTelemetryCollector, summarize_matches
from .team_spec import REPO_ROOT, TeamSpec, select_unums

BALL_CENTER = (0.0, 0.0, 0.042)
KICKOFF_SETTLE_S = 0.5
RESET_SETTLE_S = 1.0
HALFTIME_SETTLE_S = 1.0


@dataclass(frozen=True)
class BenchmarkConfig:
    """ベンチマーク実行設定。"""

    matches: int = 5
    players_per_team: int = 11
    half_duration_s: float = 300.0  # 1 ハーフのシミュレーション時間 (s)
    halves: int = 2  # 1 または 2（既定: 前後半）
    swap_sides: bool = True  # 奇数試合目で左右を入れ替え、結果は Team A 視点へ正規化
    host: str = "127.0.0.1"
    agent_port: int = 3100
    monitor_port: int = 3200
    left_slot_team: str = "BenchLeft"
    right_slot_team: str = "BenchRight"
    spawn_interval_s: float = 0.2
    connect_timeout: float = 90.0
    poll_timeout: float = 5.0

    def __post_init__(self) -> None:
        if self.matches < 1:
            raise ValueError("matches must be >= 1")
        if not 1 <= self.players_per_team <= 11:
            raise ValueError("players_per_team must be between 1 and 11")
        if self.half_duration_s <= 0:
            raise ValueError("half_duration_s must be positive")
        if self.halves not in (1, 2):
            raise ValueError("halves must be 1 or 2")
        if self.left_slot_team == self.right_slot_team:
            raise ValueError("left_slot_team and right_slot_team must differ")
        if self.spawn_interval_s < 0:
            raise ValueError("spawn_interval_s must be >= 0")


class BenchmarkRunner(Protocol):
    """1 試合を実行して Left チーム視点の `MatchResult` を返すランナーの抽象インターフェース。"""

    def run_match(self, left_team: TeamSpec, right_team: TeamSpec, match_index: int) -> MatchResult:
        ...


class ServerBenchmarkRunner:
    """`rcssserver3d`（モニターポート 3200）上で 2 チームを自動対戦させるランナー。"""

    def __init__(
        self,
        config: BenchmarkConfig = BenchmarkConfig(),
        *,
        spawn: Callable[[list[str], Path | None, bool], subprocess.Popen] | None = None,
        client_factory: Callable[[], MonitorClient] | None = None,
        repo_root: Path = REPO_ROOT,
    ) -> None:
        self.config = config
        self._spawn = spawn or self._default_spawn
        self._client_factory = client_factory or (lambda: MonitorClient(config.host, config.monitor_port))
        self._repo_root = repo_root

    @staticmethod
    def _default_spawn(cmd: list[str], cwd: Path | None, new_session: bool) -> subprocess.Popen:
        return subprocess.Popen(
            cmd,
            cwd=str(cwd) if cwd is not None else None,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            start_new_session=new_session,
        )

    def run_match(self, left_team: TeamSpec, right_team: TeamSpec, match_index: int) -> MatchResult:
        """Left に `left_team`、Right に `right_team` を配置して 1 試合を実行する（Left 視点の結果を返す）。"""
        cfg = self.config
        procs: list[tuple[subprocess.Popen, bool]] = []
        with self._client_factory() as client:
            try:
                client.wait_for_scene(cfg.connect_timeout)
                client.set_play_mode("BeforeKickOff")
                client.set_ball(BALL_CENTER)

                self._spawn_team(left_team, cfg.left_slot_team, procs)
                self._spawn_team(right_team, cfg.right_slot_team, procs)
                return self._play_match(client, match_index)
            finally:
                for proc, is_group in procs:
                    self._stop_process(proc, is_group)
                self._wait_agents_gone(client)

    def _spawn_team(self, spec: TeamSpec, slot_team_name: str, procs: list[tuple[subprocess.Popen, bool]]) -> None:
        cfg = self.config
        if spec.mode == "launch_script":
            cmd = spec.build_launch_script_command(
                host=cfg.host,
                port=cfg.agent_port,
                players_per_team=cfg.players_per_team,
                team_name=slot_team_name,
            )
            procs.append((self._spawn(cmd, spec.cwd, True), True))
            return
        for unum in select_unums(cfg.players_per_team):
            cmd = spec.build_player_command(
                host=cfg.host,
                port=cfg.agent_port,
                unum=unum,
                players_per_team=cfg.players_per_team,
                team_name=slot_team_name,
                repo_root=self._repo_root,
            )
            procs.append((self._spawn(cmd, spec.cwd, False), False))
            if cfg.spawn_interval_s > 0:
                time.sleep(cfg.spawn_interval_s)

    def _play_match(self, client: MonitorClient, match_index: int) -> MatchResult:
        cfg = self.config
        expected = cfg.players_per_team * 2
        self._wait_for_agents(client, expected)

        tracker = client.tracker
        score_left_0 = tracker.score_left or 0
        score_right_0 = tracker.score_right or 0
        collector = MatchTelemetryCollector()
        total_elapsed = 0.0

        for half in range(cfg.halves):
            kickoff_mode = "KickOff_Left" if half == 0 else "KickOff_Right"
            if half > 0:
                client.set_play_mode("BeforeKickOff")
                client.set_ball(BALL_CENTER)
                self._wait_sim(client, HALFTIME_SETTLE_S)
            total_elapsed += self._play_half(client, kickoff_mode, collector)

        tracker = client.tracker
        return collector.build_result(
            match_index=match_index,
            left_score=(tracker.score_left or 0) - score_left_0,
            right_score=(tracker.score_right or 0) - score_right_0,
            elapsed_sim_time=total_elapsed,
        )

    def _play_half(
        self,
        client: MonitorClient,
        kickoff_mode: str,
        collector: MatchTelemetryCollector,
    ) -> float:
        cfg = self.config
        client.set_ball(BALL_CENTER)
        client.set_play_mode(kickoff_mode)
        self._wait_sim(client, KICKOFF_SETTLE_S)
        collector.on_play_reset()
        client.set_play_mode("PlayOn")

        t0 = client.tracker.time or 0.0
        last_time = t0
        goal_handled = False
        while True:
            try:
                tracker = client.poll(cfg.poll_timeout)
            except TimeoutError:
                break
            now = tracker.time
            if now is None:
                continue
            last_time = now
            collector.observe(
                sim_time=now,
                play_mode=tracker.play_mode,
                ball_pos=tracker.ball_position(),
                agents=tracker.agents(),
            )
            if tracker.play_mode == "GameOver" or (now - t0) >= cfg.half_duration_s:
                break
            if tracker.play_mode in ("Goal_Left", "Goal_Right"):
                if not goal_handled:
                    goal_handled = True
                    next_kickoff = "KickOff_Right" if tracker.play_mode == "Goal_Left" else "KickOff_Left"
                    self._restart_after_goal(client, next_kickoff, collector)
            else:
                goal_handled = False
        return max(0.0, last_time - t0)

    def _restart_after_goal(
        self,
        client: MonitorClient,
        kickoff_mode: str,
        collector: MatchTelemetryCollector,
    ) -> None:
        client.set_play_mode("BeforeKickOff")
        client.set_ball(BALL_CENTER)
        self._wait_sim(client, RESET_SETTLE_S)
        client.set_ball(BALL_CENTER)
        client.set_play_mode(kickoff_mode)
        self._wait_sim(client, KICKOFF_SETTLE_S)
        client.set_play_mode("PlayOn")
        collector.on_play_reset()

    def _wait_for_agents(self, client: MonitorClient, expected: int) -> None:
        cfg = self.config
        deadline = time.monotonic() + cfg.connect_timeout
        while len(client.tracker.agents()) < expected:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError(f"only {len(client.tracker.agents())}/{expected} agents connected")
            try:
                client.poll(min(cfg.poll_timeout, remaining))
            except TimeoutError:
                continue

    def _wait_sim(self, client: MonitorClient, seconds: float) -> None:
        start = client.poll(self.config.poll_timeout).time or 0.0
        deadline = time.monotonic() + max(self.config.poll_timeout * 2.0, seconds + 5.0)
        while time.monotonic() < deadline:
            try:
                now = client.poll(self.config.poll_timeout).time or start
            except TimeoutError:
                break
            if now - start >= seconds:
                return

    @staticmethod
    def _stop_process(proc: subprocess.Popen, is_group: bool) -> None:
        if proc.poll() is not None:
            return
        if is_group and hasattr(os, "killpg"):
            try:
                os.killpg(proc.pid, signal.SIGTERM)
            except ProcessLookupError:
                return
        else:
            proc.terminate()
        try:
            proc.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            if is_group and hasattr(os, "killpg"):
                try:
                    os.killpg(proc.pid, signal.SIGKILL)
                except ProcessLookupError:
                    return
            else:
                proc.kill()
            proc.wait(timeout=5.0)

    @staticmethod
    def _wait_agents_gone(client: MonitorClient) -> None:
        deadline = time.monotonic() + 10.0
        while time.monotonic() < deadline and client.tracker.agents():
            try:
                client.poll(0.5)
            except TimeoutError:
                continue
            except (ConnectionError, RuntimeError):
                break


def run_benchmark(
    runner: BenchmarkRunner,
    team_a: TeamSpec,
    team_b: TeamSpec,
    config: BenchmarkConfig = BenchmarkConfig(),
    log: Callable[[str], None] = print,
) -> BenchmarkReport:
    """`team_a` 対 `team_b` を `config.matches` 試合実行し、`BenchmarkReport` を返す。"""
    results: list[MatchResult] = []
    for i in range(config.matches):
        swapped = config.swap_sides and (i % 2 == 1)
        if swapped:
            raw = runner.run_match(team_b, team_a, i)
            match = raw.flipped(match_index=i, swapped=True)
        else:
            match = runner.run_match(team_a, team_b, i)
        results.append(match)
        side_label = " swapped" if swapped else ""
        log(
            f"[match {i}{side_label}] {team_a.name} {match.team_a_score}-{match.team_b_score} {team_b.name}"
            f" ({match.outcome}) attack={match.team_a_attack_ratio * 100:.1f}%"
            f" falls={match.team_a_falls}/{match.team_b_falls}"
            f" repos={match.team_a_repositions}/{match.team_b_repositions}"
        )
    summary = summarize_matches(results)
    return BenchmarkReport(
        team_a_name=team_a.name,
        team_b_name=team_b.name,
        players_per_team=config.players_per_team,
        halves=config.halves,
        half_duration_s=config.half_duration_s,
        swap_sides=config.swap_sides,
        summary=summary,
        matches=tuple(results),
    )
