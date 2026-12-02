import json

import pytest

from benchmark.metrics import MatchResult
from benchmark.run_benchmark import parse_args, resolve_inputs
from benchmark.runner import BenchmarkConfig, ServerBenchmarkRunner, run_benchmark
from benchmark.team_spec import TeamSpec
from monitor.tracker import AgentState


class FakeBenchmarkRunner:
    """Left 側チーム名に応じて固定結果を返すモックランナー。"""

    def __init__(self) -> None:
        self.calls: list[tuple[str, str, int]] = []

    def run_match(self, left_team: TeamSpec, right_team: TeamSpec, match_index: int) -> MatchResult:
        self.calls.append((left_team.name, right_team.name, match_index))
        # Candidate が常に 2-1 で勝つ設定（右側に回ったら Left=Baseline が 1-2 で負ける）
        if left_team.name == "Candidate":
            return MatchResult(match_index, False, 2, 1, 0.6, 0.4, 2.0, 1, 2, 0, 1, 60.0, 100)
        return MatchResult(match_index, False, 1, 2, 0.4, 0.6, -2.0, 2, 1, 1, 0, 60.0, 100)


def test_run_benchmark_swaps_sides_and_normalizes_to_team_a():
    runner = FakeBenchmarkRunner()
    a, b = TeamSpec("Candidate"), TeamSpec("Baseline")
    cfg = BenchmarkConfig(matches=4, players_per_team=3, half_duration_s=30.0, swap_sides=True)
    report = run_benchmark(runner, a, b, cfg, log=lambda _: None)

    assert [(l, r) for l, r, _ in runner.calls] == [
        ("Candidate", "Baseline"),
        ("Baseline", "Candidate"),
        ("Candidate", "Baseline"),
        ("Baseline", "Candidate"),
    ]
    assert [m.swapped for m in report.matches] == [False, True, False, True]
    assert report.summary.wins == 4 and report.summary.losses == 0
    assert report.summary.goals_for == 8 and report.summary.goals_against == 4
    assert report.summary.mean_ball_x == pytest.approx(2.0)


class _FakeTracker:
    def __init__(self, frames: list[dict]) -> None:
        self._frames = frames
        self._idx = 0

    def advance(self) -> None:
        if self._idx + 1 < len(self._frames):
            self._idx += 1

    @property
    def _cur(self) -> dict:
        return self._frames[self._idx]

    @property
    def time(self):
        return self._cur["time"]

    @property
    def play_mode(self):
        return self._cur["play_mode"]

    @property
    def score_left(self):
        return self._cur["score_left"]

    @property
    def score_right(self):
        return self._cur["score_right"]

    def ball_position(self):
        return self._cur["ball"]

    def agents(self):
        return self._cur["agents"]


class _FakeMonitorClient:
    def __init__(self, frames: list[dict]) -> None:
        self.tracker = _FakeTracker(frames)
        self.modes: list[str] = []

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return None

    def wait_for_scene(self, timeout: float) -> None:
        return None

    def set_play_mode(self, mode: str) -> None:
        self.modes.append(mode)

    def set_ball(self, pos) -> None:
        return None

    def poll(self, timeout: float | None = None):
        self.tracker.advance()
        return self.tracker


class _FakeProc:
    def __init__(self) -> None:
        self.terminated = False

    def poll(self):
        return 0 if self.terminated else None

    def terminate(self) -> None:
        self.terminated = True

    def wait(self, timeout: float | None = None) -> int:
        return 0

    def kill(self) -> None:
        self.terminated = True


def test_server_benchmark_runner_two_halves_and_goal_restart():
    agents = [AgentState("Left", 10, (-0.5, 0.0, 0.38), 0.0), AgentState("Right", 10, (0.5, 0.0, 0.38), 0.0)]
    # ハーフタイムの再 beam 相当: 後半は両チームとも大きく離れた位置から再開する
    agents_2nd = [AgentState("Left", 10, (-10.0, 3.0, 0.38), 0.0), AgentState("Right", 10, (10.0, -3.0, 0.38), 0.0)]
    frames = [
        {"time": 0.0, "play_mode": "BeforeKickOff", "score_left": 0, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        # 前半 kickoff settle -> PlayOn -> Goal_Left -> restart -> 前半終了
        {"time": 0.0, "play_mode": "KickOff_Left", "score_left": 0, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 0.6, "play_mode": "KickOff_Left", "score_left": 0, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 1.0, "play_mode": "PlayOn", "score_left": 0, "score_right": 0, "ball": (5.0, 0.0, 0.042), "agents": agents},
        {"time": 2.0, "play_mode": "Goal_Left", "score_left": 1, "score_right": 0, "ball": (15.1, 0.0, 0.1), "agents": agents},
        {"time": 2.0, "play_mode": "BeforeKickOff", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 3.1, "play_mode": "BeforeKickOff", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 3.1, "play_mode": "KickOff_Right", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 3.7, "play_mode": "KickOff_Right", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 11.0, "play_mode": "PlayOn", "score_left": 1, "score_right": 0, "ball": (3.0, 0.0, 0.042), "agents": agents},
        # ハーフタイム settle -> 後半 KickOff_Right -> GameOver で終了
        {"time": 11.0, "play_mode": "BeforeKickOff", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents},
        {"time": 12.1, "play_mode": "BeforeKickOff", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents_2nd},
        {"time": 12.1, "play_mode": "KickOff_Right", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents_2nd},
        {"time": 12.7, "play_mode": "KickOff_Right", "score_left": 1, "score_right": 0, "ball": (0.0, 0.0, 0.042), "agents": agents_2nd},
        {"time": 15.0, "play_mode": "PlayOn", "score_left": 1, "score_right": 1, "ball": (-4.0, 0.0, 0.042), "agents": agents_2nd},
        {"time": 23.0, "play_mode": "GameOver", "score_left": 1, "score_right": 1, "ball": (0.0, 0.0, 0.042), "agents": agents_2nd},
        {"time": 23.2, "play_mode": "GameOver", "score_left": 1, "score_right": 1, "ball": (0.0, 0.0, 0.042), "agents": []},
    ]
    fake_client = _FakeMonitorClient(frames)
    spawned: list[_FakeProc] = []

    def fake_spawn(cmd, cwd, new_session):
        p = _FakeProc()
        spawned.append(p)
        return p

    cfg = BenchmarkConfig(matches=1, players_per_team=1, half_duration_s=10.0, halves=2, spawn_interval_s=0.0)
    runner = ServerBenchmarkRunner(cfg, spawn=fake_spawn, client_factory=lambda: fake_client)
    res = runner.run_match(TeamSpec("A"), TeamSpec("B"), 0)

    assert res.team_a_score == 1 and res.team_b_score == 1
    assert res.team_a_repositions == 0 and res.team_b_repositions == 0
    assert "KickOff_Left" in fake_client.modes and "KickOff_Right" in fake_client.modes
    assert len(spawned) == 2 and all(p.terminated for p in spawned)


def test_cli_resolve_inputs_merges_preset_and_overrides(tmp_path):
    preset = tmp_path / "p.json"
    preset.write_text(
        json.dumps({
            "matches": 3,
            "players": 5,
            "left": {"name": "LeftA", "extra_args": ["--tactics-params", "a.json"]},
            "right": {"name": "RightB"},
        }),
        encoding="utf-8",
    )
    args = parse_args([
        "--preset", str(preset),
        "--matches", "6",
        "--left-args", "--fat-proxy",
        "--no-swap-sides",
    ])
    a, b, cfg = resolve_inputs(args)
    assert a.name == "LeftA" and a.extra_args == ("--tactics-params", "a.json", "--fat-proxy")
    assert b.name == "RightB"
    assert cfg.matches == 6 and cfg.players_per_team == 5 and cfg.swap_sides is False
