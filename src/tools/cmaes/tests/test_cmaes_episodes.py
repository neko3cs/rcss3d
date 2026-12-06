"""MonitorEpisodeRunner を、サーバー・エージェントなしの偽クライアント／偽プロセスで検証する。"""

import dataclasses
import math
from pathlib import Path

import pytest

from cmaes.episodes import MonitorEpisodeRunner
from cmaes.start import KICK_BALL_OFFSET, StartPose, default_start, kick_start
from cmaes.evaluators import create_evaluator, walk_should_stop
from cmaes.parallel import RecoveringRunner
from monitor.tracker import AgentState


class FakeTracker:
    def __init__(self):
        self.time = None
        self._agents = []
        self.ball = None

    def agents(self):
        return list(self._agents)

    def ball_position(self):
        return self.ball


class FakeClient:
    """`script` の (time, agent_xyz, ball) を poll のたびに 1 つ進める。選手は最初の poll から存在する。"""

    def __init__(self, script):
        self.tracker = FakeTracker()
        self.script, self.i, self.sent = list(script), 0, []
        self.present = True

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False

    def wait_for_scene(self, timeout=10.0):
        return self.tracker

    def wait_until(self, predicate, timeout=10.0):
        if predicate(self.tracker):
            return self.tracker
        self.tracker._agents = [AgentState("Left", 2, (-3.0, 0.0, 0.38), 0.0)] if self.present else []
        if not predicate(self.tracker):
            raise TimeoutError("condition not met")
        return self.tracker

    def set_time(self, seconds=0.0):
        self.sent.append(("time", seconds))

    def set_play_mode(self, mode):
        self.sent.append(("mode", mode))

    def set_agent(self, unum, team, pos, rot=None):
        self.sent.append(("agent", unum, team, tuple(pos), rot))

    def set_ball(self, pos, vel=(0, 0, 0)):
        self.sent.append(("ball", tuple(pos)))

    def poll(self, timeout=None):
        if self.i >= len(self.script):
            raise TimeoutError("no more messages")
        t, pos, ball, *rest = self.script[self.i]
        self.i += 1
        self.tracker.time = t
        self.tracker._agents = [AgentState("Left", 2, pos, rest[0] if rest else 0.0)] if self.present else []
        self.tracker.ball = ball
        return self.tracker


class FakeProc:
    def __init__(self):
        self.terminated = False

    def terminate(self):
        self.terminated = True

    def wait(self, timeout=None):
        return 0

    def kill(self):
        raise AssertionError("should not need kill")


def make_runner(client, procs, **kw):
    def spawn(cmd):
        proc = FakeProc()
        proc.cmd = cmd
        procs.append(proc)
        return proc

    return MonitorEpisodeRunner(agent_command=["dotnet", "Rcss3d.Agent.dll"], spawn=spawn, client_factory=lambda: client, **kw)


def script(zs, dt=0.5, t0=100.0, x0=-3.0):
    return [(t0 + i * dt, (x0 + 0.2 * i, 0.0, z), None) for i, z in enumerate(zs)]


def test_walk_episode_resets_positions_records_relative_time_and_stops_agent():
    client = FakeClient(script([0.38] * 10))
    procs = []
    runner = make_runner(client, procs)

    trace = runner.run("walk", {"stepPeriod": 0.31}, walk_should_stop, episode_sec=2.0)

    assert ("mode", "PlayOn") in client.sent
    assert client.sent.index(("time", 0.0)) < client.sent.index(("mode", "PlayOn"))  # 時刻を 0 へ戻してから PlayOn
    assert ("agent", 2, "Left", (-3.0, 0.0, 0.4), 0.0) in client.sent
    assert trace.samples[0].t == 0.0
    assert trace.samples[-1].t == pytest.approx(2.0)  # episode_sec でそこまでの観測を打ち切る
    assert procs[0].terminated
    cmd = procs[0].cmd
    assert cmd[:2] == ["dotnet", "Rcss3d.Agent.dll"]
    assert "--walk-params" in cmd and cmd[cmd.index("--walk") + 1:cmd.index("--walk") + 4] == ["1", "0", "0"]
    assert "--no-draw" in cmd


def test_early_stop_on_fall_ends_episode_before_time_limit():
    client = FakeClient(script([0.38, 0.38, 0.10, 0.10, 0.10, 0.10]))
    runner = make_runner(client, [])

    trace = runner.run("walk", {}, walk_should_stop, episode_sec=30.0)

    assert len(trace.samples) == 3 and trace.samples[-1].agent[2] == 0.10


def test_end_to_end_with_evaluator_scores_fall_lower_than_stable_walk():
    stable = create_evaluator("walk", make_runner(FakeClient(script([0.38] * 12)), []), 5.0).evaluate({})
    fell = create_evaluator("walk", make_runner(FakeClient(script([0.38, 0.38, 0.10] + [0.10] * 9)), []), 5.0).evaluate({})
    assert stable.score > fell.score
    assert fell.metrics["fell"] is True


def test_server_stall_returns_partial_trace_instead_of_raising():
    client = FakeClient(script([0.38, 0.38], x0=-0.17))
    trace = make_runner(client, []).run("kick", {}, walk_should_stop, episode_sec=10.0)
    assert len(trace.samples) == 2


def test_params_file_contains_only_given_keys_and_is_removed_after_episode():
    seen = {}

    def spawn(cmd):
        path = Path(cmd[cmd.index("--kick-params") + 1])
        seen["text"] = path.read_text(encoding="utf-8")
        seen["path"] = path
        return FakeProc()

    runner = MonitorEpisodeRunner(spawn=spawn, client_factory=lambda: FakeClient(script([0.38, 0.38], x0=-0.17)))
    runner.run("kick", {"gain": 0.6}, walk_should_stop, episode_sec=1.0)

    assert '"gain": 0.6' in seen["text"] and "leanTime" not in seen["text"]
    assert not seen["path"].exists()


def test_build_command_per_task_and_robot_type():
    r = MonitorEpisodeRunner(agent_command=["a"], robot_type=4, team="T", unum=5, agent_port=3101)
    getup = r.build_command("getup", Path("g.json"))
    assert getup[getup.index("--getup-params") + 1] == "g.json"
    assert getup[getup.index("--fall-test") + 1] == "front"
    assert getup[getup.index("--type") + 1] == "4" and getup[getup.index("--port") + 1] == "3101"
    kick = r.build_command("kick", Path("k.json"))
    assert kick[kick.index("--kick-test") + 1] == "basic" and "--soccer" not in kick


def test_build_command_uses_the_fall_direction_of_the_start_pose_for_getup_only():
    r = MonitorEpisodeRunner(agent_command=["a"])
    back = dataclasses.replace(default_start("getup"), fall="back")
    getup = r.build_command("getup", Path("g.json"), back)
    assert getup[getup.index("--fall-test") + 1] == "back" and getup.count("--fall-test") == 1
    assert "--fall-test" not in r.build_command("walk", Path("w.json"), dataclasses.replace(default_start("walk"), fall="back"))


def test_kick_start_puts_the_ball_in_front_of_the_right_foot():
    # SoccerDecisionMaker.KickBallOffset = (0.17, -0.08)。蹴れる範囲は前方 0.10〜0.28 m・左 -0.15〜0 m
    assert default_start("kick") == StartPose((-0.17, 0.08), 0.0, (0.0, 0.0, 0.042))
    pose = kick_start((1.0, 2.0, 0.042), 90.0)
    yaw = math.radians(pose.yaw_deg)
    dx, dy = 1.0 - pose.xy[0], 2.0 - pose.xy[1]
    fwd, left = dx * math.cos(yaw) + dy * math.sin(yaw), -dx * math.sin(yaw) + dy * math.cos(yaw)
    assert (fwd, left) == pytest.approx(KICK_BALL_OFFSET)
    assert 0.10 <= KICK_BALL_OFFSET[0] <= 0.28 and -0.15 <= KICK_BALL_OFFSET[1] <= 0.0


def test_runner_passes_the_fall_direction_to_the_agent_command():
    procs = []
    client = FakeClient(script([0.38, 0.38]))
    pose = StartPose((-3.0, 0.0), 0.0, (3.0, 3.0, 0.042), fall="back")
    make_runner(client, procs).run("getup", {}, walk_should_stop, episode_sec=0.5, start=pose)
    assert procs[0].cmd[procs[0].cmd.index("--fall-test") + 1] == "back"


def test_stale_pre_placement_frames_are_skipped_and_t0_starts_at_placed_frame():
    stale = [
        (99.0, (-15.0, 0.0, 0.38), None),  # 配置前のスポーン位置
        (99.5, (-3.0, 0.0, 0.38), None, 90.0),  # 位置は合うが向きが未反映
        (99.7, (-3.0, 0.0, 0.38), (0.0, 0.0, 0.042)),  # ボールが未反映
    ]
    placed = [(100.0 + i * 0.5, (-3.0 + 0.2 * i, 0.0, 0.38), (3.0, 3.0, 0.042), 3.0) for i in range(8)]
    client = FakeClient(stale + placed)

    trace = make_runner(client, []).run("walk", {}, walk_should_stop, episode_sec=2.0)

    assert trace.samples[0].t == 0.0
    assert trace.samples[0].agent == (-3.0, 0.0, 0.38) and trace.samples[0].ball == (3.0, 3.0, 0.042)
    assert all(abs(s.agent[0] + 15.0) > 1.0 and s.yaw_deg == 3.0 for s in trace.samples)
    assert trace.samples[-1].t == pytest.approx(2.0)  # episode_sec は配置反映時刻から測る
    assert len(trace.samples) == 5


def test_placement_yaw_check_wraps_around_180():
    client = FakeClient([(100.0 + i * 0.5, (-3.0, 0.0, 0.38), None, 355.0) for i in range(3)])
    trace = make_runner(client, []).run("walk", {}, walk_should_stop, episode_sec=10.0)
    assert len(trace.samples) == 3


def test_stall_before_placement_returns_empty_trace():
    client = FakeClient(script([0.38] * 3, x0=-15.0))
    trace = make_runner(client, []).run("walk", {}, walk_should_stop, episode_sec=10.0)
    assert trace.samples == ()


def test_placement_wait_is_bounded_even_if_frames_keep_arriving(monkeypatch):
    clock = iter(range(0, 1000, 10))
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: float(next(clock)))
    client = FakeClient(script([0.38] * 50, x0=-15.0))
    trace = make_runner(client, [], connect_timeout=15.0).run("walk", {}, walk_should_stop, episode_sec=10.0)
    assert trace.samples == ()
    assert client.i < 5  # 期限切れで打ち切り、残りのフレームを消費しない


class StalledClient(FakeClient):
    """配置反映後 `ok_frames` フレームでシミュレーション時刻が止まり、以後もフレームだけは届き続ける。
    `readable=False` なら時刻・選手の読めないフレームが届く。"""

    def __init__(self, script, ok_frames, readable=True, creep=0.0):
        super().__init__(script)
        self.ok_frames, self.readable, self.creep = ok_frames, readable, creep
        self.tracker.play_mode = "PlayOn"

    def poll(self, timeout=None):
        if self.i < self.ok_frames:
            return super().poll(timeout)
        self.i += 1
        if not self.readable:
            self.tracker.time, self.tracker._agents = None, []
        if self.creep and self.tracker.time is not None:
            self.tracker.time += self.creep  # 時刻はごくわずかずつ進む（停止ではなく遅い）
        return self.tracker  # readable なら位置は直前のまま


@pytest.mark.parametrize("readable", [True, False])
def test_observation_is_bounded_by_wall_clock_when_sim_time_stops(monkeypatch, readable):
    clock = iter(range(0, 10_000, 5))
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: float(next(clock)))
    client = StalledClient(script([0.38] * 3), ok_frames=3, readable=readable, creep=0.001)
    runner = make_runner(client, [], observe_time_factor=2.0, observe_margin=30.0)

    with pytest.raises(RuntimeError, match="wall-clock") as err:
        runner.run("walk", {}, walk_should_stop, episode_sec=15.0)

    assert client.i < 30  # 15×2+30=60 秒相当で打ち切る（ハングしない）
    # 原因を追えるよう、進んだシミュレーション時間と試合状態を添える
    assert "sim elapsed 1.00s" in str(err.value) and "play mode PlayOn" in str(err.value)
    if readable:
        assert "server time 101.0" in str(err.value)  # 101.0 + creep


def test_stalled_episode_is_retried_after_server_restart(monkeypatch):
    clock = iter(range(0, 100_000))
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: float(next(clock)))
    clients = iter([StalledClient(script([0.38] * 3), ok_frames=3), FakeClient(script([0.38] * 10))])
    current = {}

    def factory():
        current.setdefault("c", next(clients))
        return current["c"]

    restarts = []

    def restart():
        restarts.append(1)
        current.pop("c")

    inner = MonitorEpisodeRunner(spawn=lambda cmd: FakeProc(), client_factory=factory, observe_margin=1000.0)
    runner = RecoveringRunner(inner, restart, max_retries=2, log=lambda *_: None)

    trace = runner.run("walk", {}, walk_should_stop, episode_sec=2.0)

    assert restarts == [1]
    assert trace.samples[-1].t == pytest.approx(2.0)


def test_episode_uses_given_start_pose():
    from cmaes.start import StartPose

    client = FakeClient(script([0.38] * 4, x0=-2.9))
    client.wait_until = lambda predicate, timeout=10.0: client.tracker
    client.tracker._agents = [AgentState("Left", 2, (-2.9, 0.05, 0.38), 4.0)]
    procs = []
    pose = StartPose((-2.9, 0.05), 4.0, (3.0, 3.0, 0.042))
    trace = make_runner(client, procs).run("walk", {}, walk_should_stop, episode_sec=1.0, start=pose)
    assert ("agent", 2, "Left", (-2.9, 0.05, 0.4), 4.0) in client.sent
    assert ("ball", (3.0, 3.0, 0.042)) in client.sent
    assert trace.samples


def test_episode_reconnects_while_server_is_starting():
    good = FakeClient(script([0.38] * 6))

    class ClosingClient(FakeClient):
        def wait_for_scene(self, timeout=10.0):
            raise ConnectionError("monitor connection closed by server")

    clients = [ClosingClient([]), ClosingClient([]), good]
    runner = MonitorEpisodeRunner(agent_command=["dotnet", "x.dll"], spawn=lambda cmd: FakeProc(),
                                  client_factory=lambda: clients.pop(0), reconnect_interval=0.0)
    assert runner.run("walk", {}, walk_should_stop, episode_sec=1.0).samples
    assert clients == []


def test_episode_gives_up_reconnecting_after_timeout():
    class ClosingClient(FakeClient):
        def wait_for_scene(self, timeout=10.0):
            raise ConnectionError("closed")

    runner = MonitorEpisodeRunner(agent_command=["dotnet", "x.dll"], spawn=lambda cmd: FakeProc(),
                                  client_factory=lambda: ClosingClient([]), connect_timeout=0.05, reconnect_interval=0.01)
    with pytest.raises(ConnectionError):
        runner.run("walk", {}, walk_should_stop, episode_sec=1.0)


def test_stopped_server_clock_raises_with_diagnostics_instead_of_walking_to_the_deadline(monkeypatch):
    clock = iter(range(0, 10_000))  # monotonic が 1 呼び出しごとに 1 秒進む
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: float(next(clock)))
    client = StalledClient(script([0.38] * 3), ok_frames=3)
    runner = make_runner(client, [], stall_frames=30, stall_sec=2.0)

    with pytest.raises(RuntimeError, match="server time stalled") as err:
        runner.run("walk", {}, walk_should_stop, episode_sec=15.0)

    assert "server time stalled at 101.0" in str(err.value) and "play mode PlayOn" in str(err.value)
    assert 3 + 30 <= client.i < 50  # 30 フレーム溜まった時点で打ち切る（実時間上限まで待たない）


def test_stalled_clock_needs_both_frame_count_and_wall_clock(monkeypatch):
    # 実時間がほとんど進まない（溜まっていた古いフレームを読み捨てているだけ）なら時刻停止とはみなさない
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: 0.0)
    client = StalledClient(script([0.38] * 3), ok_frames=3)
    real_poll = client.poll

    def limited_poll(timeout=None):
        if client.i >= 20:
            raise TimeoutError("no more messages")
        return real_poll(timeout)

    client.poll = limited_poll
    runner = make_runner(client, [], stall_frames=5, stall_sec=2.0, observe_margin=10**9)
    trace = runner.run("walk", {}, walk_should_stop, episode_sec=15.0)  # 例外にならず、フレームが尽きるまで観測する
    assert len(trace.samples) == 20  # 例外にならず、用意した 20 フレームぶんを観測した


def test_stopped_server_clock_is_retried_after_server_restart(monkeypatch):
    clock = iter(range(0, 100_000))
    monkeypatch.setattr("cmaes.episodes.time.monotonic", lambda: float(next(clock)))
    clients = iter([StalledClient(script([0.38] * 3), ok_frames=3), FakeClient(script([0.38] * 10))])
    current = {}

    def factory():
        current.setdefault("c", next(clients))
        return current["c"]

    restarts = []
    inner = MonitorEpisodeRunner(spawn=lambda cmd: FakeProc(), client_factory=factory)
    runner = RecoveringRunner(inner, lambda: (restarts.append(1), current.pop("c")), max_retries=2, log=lambda *_: None)

    trace = runner.run("walk", {}, walk_should_stop, episode_sec=2.0)

    assert restarts == [1]
    assert trace.samples[-1].t == pytest.approx(2.0)
