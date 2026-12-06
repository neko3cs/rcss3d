"""実機エピソード実行: 事前ビルド済み .NET エージェントを起動し、モニターポート (3200) で位置をリセット・観測する。

1 エピソード = 候補パラメータ JSON を書く → エージェント起動 → PlayOn にして初期位置へ配置 →
`episode_sec`（シミュレーション時間）または早期打ち切り条件まで観測 → エージェント停止。
"""

from __future__ import annotations

import math
import subprocess
import tempfile
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Mapping, Protocol, Sequence

from monitor import MonitorClient, MonitorTracker
from monitor.tracker import AgentState

from .evaluators import EpisodeTrace, Sample, StopPredicate
from .space import get_space
from .start import StartPose, default_start

# タスク別のエージェント起動引数とパラメータ JSON のオプション名。キックは `--kick-test` で中腰に立ち、
# 直立が 1.5 s 続いたらその場で 1 回だけ蹴る（サッカーの意思決定による位置合わせのばらつきを評価から除く）。
# 起き上がりの転倒方向は初期配置（`StartPose.fall`）で上書きできる
_SCENARIOS: dict[str, tuple[str, list[str]]] = {
    "walk": ("--walk-params", ["--walk", "1", "0", "0"]),
    "kick": ("--kick-params", ["--kick-test", "basic"]),
    "getup": ("--getup-params", ["--fall-test", "front"]),
}


class AgentProcess(Protocol):
    def terminate(self) -> None: ...
    def wait(self, timeout: float | None = None) -> object: ...
    def kill(self) -> None: ...


def default_agent_command(repo_root: Path) -> list[str]:
    """事前ビルド済み DLL を直接実行する（`make agent-build` 後）。ビルドは評価ごとに行わない。"""
    dll = repo_root / "src" / "agents" / "Rcss3d.Agent" / "bin" / "Debug" / "net11.0" / "Rcss3d.Agent.dll"
    return ["dotnet", str(dll)]


@dataclass
class MonitorEpisodeRunner:
    host: str = "localhost"
    agent_port: int = 3100
    monitor_port: int = 3200
    team: str = "CMAES"
    unum: int = 2
    agent_command: Sequence[str] = field(default_factory=lambda: ["dotnet", "Rcss3d.Agent.dll"])
    robot_type: int | None = None
    spawn: Callable[[list[str]], AgentProcess] = lambda cmd: subprocess.Popen(  # noqa: E731
        cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL
    )
    client_factory: Callable[[], MonitorClient] | None = None
    connect_timeout: float = 15.0
    reconnect_interval: float = 0.5
    poll_timeout: float = 5.0
    place_tolerance_m: float = 0.25
    place_tolerance_deg: float = 15.0
    # 配置反映後の観測にかけてよい実時間 = episode_sec × observe_time_factor + observe_margin（秒）
    observe_time_factor: float = 2.0
    observe_margin: float = 30.0
    # 配置反映後、フレームが `stall_frames` 個以上・実時間 `stall_sec` 秒以上届いてもサーバー時刻が進まなければ時刻停止とみなす
    stall_frames: int = 30
    stall_sec: float = 2.0

    def _client(self) -> MonitorClient:
        if self.client_factory is not None:
            return self.client_factory()
        return MonitorClient(self.host, self.monitor_port)

    def build_command(self, task: str, params_path: Path, start: StartPose | None = None) -> list[str]:
        option, scenario = _SCENARIOS[task]
        if task == "getup" and start is not None and start.fall is not None:
            scenario = ["--fall-test", start.fall]
        cmd = [*self.agent_command, "--host", self.host, "--port", str(self.agent_port),
               "--team", self.team, "--unum", str(self.unum), "--no-draw"]
        if self.robot_type is not None:
            cmd += ["--type", str(self.robot_type)]
        return [*cmd, option, str(params_path), *scenario]

    def run(
        self,
        task: str,
        params: Mapping[str, float],
        stop: StopPredicate,
        episode_sec: float,
        start: StartPose | None = None,
    ) -> EpisodeTrace:
        space = get_space(task)
        with tempfile.TemporaryDirectory(prefix="rcss3d-cmaes-") as tmp:
            params_path = Path(tmp) / f"{task}.json"
            space.save_json(params_path, params)
            pose = start or default_start(task)
            (px, py), yaw, ball = pose.xy, pose.yaw_deg, pose.ball
            client = self._connect()
            try:
                proc = self.spawn(self.build_command(task, params_path, pose))
                try:
                    return self._observe(client, task, stop, episode_sec, (px, py), yaw, ball)
                finally:
                    self._stop_agent(proc)
                    self._wait_agent_gone(client)
            finally:
                client.__exit__(None, None, None)

    def _connect(self) -> MonitorClient:
        """モニターへ接続してシーンを受け取るまで待つ。起動直後のサーバーはポートが開いていても接続をすぐ閉じるので、
        `connect_timeout` までつなぎ直す。"""
        deadline = time.monotonic() + self.connect_timeout
        while True:
            client = self._client()
            try:
                client.__enter__()
                client.wait_for_scene(max(0.5, deadline - time.monotonic()))
                return client
            except (ConnectionError, TimeoutError):  # ConnectionRefusedError も ConnectionError の派生
                client.__exit__(None, None, None)
                if time.monotonic() >= deadline:
                    raise
                time.sleep(self.reconnect_interval)

    def _is_present(self, tracker: MonitorTracker) -> bool:
        return any(a.team == "Left" and a.unum == self.unum for a in tracker.agents())

    def _is_placed(self, me: AgentState, tracker: MonitorTracker, xy, yaw, ball) -> bool:
        """`set_agent` / `set_ball` がフレームに反映済みか（反映前のスポーン位置などのフレームを除外する）。"""
        if math.hypot(me.pos[0] - xy[0], me.pos[1] - xy[1]) > self.place_tolerance_m:
            return False
        if abs((me.yaw_deg - yaw + 180.0) % 360.0 - 180.0) > self.place_tolerance_deg:
            return False
        b = tracker.ball_position()
        return b is None or math.hypot(b[0] - ball[0], b[1] - ball[1]) <= self.place_tolerance_m

    def _observe(self, client, task, stop, episode_sec, xy, yaw, ball) -> EpisodeTrace:
        client.wait_until(self._is_present, self.connect_timeout)
        # 高速モードのサーバーは累積時刻が上限（RuleHalfTime）に達すると GameOver / BeforeKickOff で時刻が止まるため、
        # 毎エピソード 0 へ戻してから PlayOn にする
        client.set_time(0.0)
        client.set_play_mode("PlayOn")
        client.set_agent(self.unum, "Left", (xy[0], xy[1], 0.4), rot=yaw)
        client.set_ball(ball)
        samples: list[Sample] = []
        t0: float | None = None
        # 配置コマンド反映前に届く（キュー済み・生成済みの）フレームを samples[0] にしないよう、反映を待つ上限
        place_deadline = time.monotonic() + self.connect_timeout
        observe_deadline: float | None = None
        last_now: float | None = None
        last_progress = 0.0
        same_frames = 0
        while True:
            try:
                tracker = client.poll(self.poll_timeout)
            except TimeoutError:
                break  # サーバーが進まない（エージェント切断など）。ここまでの観測で評価する
            if observe_deadline is not None and time.monotonic() > observe_deadline:
                # フレームは届き続けるのにシミュレーション時刻が episode_sec まで進まない。
                # 途中までの観測で採点すると誤ったスコアになるので、エラーにして再起動・再試行に任せる
                raise RuntimeError(self._overrun_message(episode_sec, samples, tracker))
            now = tracker.time
            me = next((a for a in tracker.agents() if a.team == "Left" and a.unum == self.unum), None)
            if now is None or me is None:
                if t0 is None and time.monotonic() > place_deadline:
                    break
                continue
            if t0 is None:
                if not self._is_placed(me, tracker, xy, yaw, ball):
                    if time.monotonic() > place_deadline:
                        break  # 配置が反映されないまま。誤った初期位置で評価しないよう空の観測で返す
                    continue
                t0 = now
                observe_deadline = time.monotonic() + episode_sec * self.observe_time_factor + self.observe_margin
                last_now, last_progress, same_frames = now, time.monotonic(), 0
            elif now != last_now:
                last_now, last_progress, same_frames = now, time.monotonic(), 0
            else:
                same_frames += 1
                if same_frames >= self.stall_frames and time.monotonic() - last_progress >= self.stall_sec:
                    raise RuntimeError(self._stall_message(samples, tracker, same_frames))
            samples.append(Sample(now - t0, me.pos, me.yaw_deg, tracker.ball_position()))
            if now - t0 >= episode_sec or stop(samples):
                break
        return EpisodeTrace(tuple(samples), episode_sec)

    def _stall_message(self, samples: Sequence[Sample], tracker: MonitorTracker, frames: int) -> str:
        """サーバー時刻の停止（累積時間の上限到達による GameOver 等）を追えるよう、止まった時刻と試合状態を添える。"""
        elapsed = f"{samples[-1].t:.2f}s" if samples else "n/a"
        return (
            f"server time stalled at {tracker.time} for {frames} frames / {self.stall_sec}s+ of wall-clock time"
            f" ({len(samples)} samples, sim elapsed {elapsed}, play mode {getattr(tracker, 'play_mode', None)})"
        )

    def _overrun_message(self, episode_sec: float, samples: Sequence[Sample], tracker: MonitorTracker) -> str:
        """実時間の上限超過の原因を追えるよう、進んだシミュレーション時間・最終時刻・試合状態を添える。"""
        elapsed = f"{samples[-1].t:.2f}s" if samples else "n/a"
        return (
            f"episode did not finish within {self.observe_time_factor} x {episode_sec}s"
            f" + {self.observe_margin}s of wall-clock time ({len(samples)} samples,"
            f" sim elapsed {elapsed}, server time {tracker.time}, play mode {getattr(tracker, 'play_mode', None)})"
        )

    @staticmethod
    def _stop_agent(proc: AgentProcess) -> None:
        proc.terminate()
        try:
            proc.wait(timeout=5.0)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait(timeout=5.0)

    def _wait_agent_gone(self, client: MonitorClient) -> None:
        """次のエピソードで同じ背番号を再登録できるよう、サーバーが選手を取り除くまで少し待つ。"""
        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline and self._is_present(client.tracker):
            try:
                client.poll(0.5)
            except (TimeoutError, ConnectionError):
                break
