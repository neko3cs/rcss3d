import json
import subprocess
from contextlib import nullcontext
from types import SimpleNamespace
from unittest.mock import Mock

import pytest

pytest.importorskip("cma")

from tactics.evaluator import MatchMetrics  # noqa: E402
from tactics.match_runner import (  # noqa: E402
    MatchConfig,
    RecoveringMatchRunner,
    ServerMatchRunner,
    command_server_restarter,
)
from tactics.optimizer import TacticsOptimizerConfig, compare_tactics, optimize_tactics  # noqa: E402
from tactics.run_tactics import build_parser  # noqa: E402
from tactics.space import TACTICS_SPACE as S  # noqa: E402

TARGET = 0.7


def closeness(params) -> float:
    unit = S.encode(params)
    return -sum((u - TARGET) ** 2 for u in unit)


class FakeRunner:
    """既知の最適点（単位空間の 0.7）に近いほど強い疑似対戦。強さの差が左チームの得点差に出る。"""

    def __init__(self):
        self.calls = 0

    def run_match(self, left, right):
        self.calls += 1
        diff = closeness(left) - closeness(right)
        goals = round(max(-3.0, min(3.0, diff * 4)))
        attack = 0.5 + max(-0.4, min(0.4, diff))
        return MatchMetrics(max(goals, 0), max(-goals, 0), 5.0 * diff, attack, 15.0 - 5.0 * attack, 45.0, 100,
                            defense_ratio=1.0 - attack, min_ball_to_own_goal=15.0 - 5.0 * (1.0 - attack))


def quiet(_):
    pass


def logs(out):
    return [json.loads(line) for line in (out / "generations.jsonl").read_text(encoding="utf-8").splitlines()]


def test_fixed_opponent_improves_and_writes_artifacts(tmp_path):
    runner = FakeRunner()
    config = TacticsOptimizerConfig(generations=12, popsize=8, seed=3, output_dir=tmp_path)
    result = optimize_tactics(runner, S, S.initial_unit(), config, log=quiet)
    assert result.best_score > result.baseline_score
    assert closeness(result.best_params) > closeness(S.defaults())
    S.validate_params(result.best_params)
    for name in ("generations.jsonl", "best_params.json", "summary.json"):
        assert (tmp_path / name).exists()
    summary = json.loads((tmp_path / "summary.json").read_text())
    assert summary["opponent_mode"] == "fixed" and summary["generations"] == result.generations
    events = [r["event"] for r in logs(tmp_path)]
    assert events[0] == "baseline" and events[-1] == "result" and events.count("generation") == result.generations
    assert S.load_params(tmp_path / "best_params.json") == pytest.approx(result.best_params)


def test_selfplay_updates_opponent_and_swap_sides_doubles_matches(tmp_path):
    runner = FakeRunner()
    config = TacticsOptimizerConfig(generations=5, popsize=6, seed=2, opponent_mode="selfplay", swap_sides=True,
                                    output_dir=tmp_path)
    result = optimize_tactics(runner, S, S.initial_unit(), config, log=quiet)
    assert result.opponent_updates >= 1
    assert result.matches == result.evaluations * 2 == runner.calls
    assert result.best_score > 0
    assert closeness(result.best_params) > closeness(S.defaults())


class LosingRunner:
    """常に左チームが劣位（0-1 の敗戦・自陣側にボールが偏る）になる疑似対戦。"""

    def __init__(self, left_score=0, right_score=1):
        self.left_score, self.right_score = left_score, right_score

    def run_match(self, left, right):
        return MatchMetrics(self.left_score, self.right_score, -3.0, 0.3, 14.0, 45.0, 100,
                            defense_ratio=0.7, min_ball_to_own_goal=5.0)


@pytest.mark.parametrize("scores", [(0, 0), (0, 1)])
def test_selfplay_does_not_update_opponent_on_draw_or_loss(scores):
    config = TacticsOptimizerConfig(generations=3, popsize=4, seed=1, opponent_mode="selfplay")
    result = optimize_tactics(LosingRunner(*scores), S, S.initial_unit(), config, log=quiet)
    assert result.opponent_updates == 0


def test_ipop_restart_and_stagnation():
    config = TacticsOptimizerConfig(generations=4, popsize=4, restarts=1, stagnation_gens=2, seed=1)
    result = optimize_tactics(FakeRunner(), S, S.initial_unit(), config, log=quiet)
    assert result.runs == 2 and len(result.stopped_by) == 2


def test_swap_side_scores_are_symmetric_for_equal_params():
    runner = FakeRunner()
    cfg = TacticsOptimizerConfig(generations=1, popsize=4, swap_sides=True)
    r = optimize_tactics(runner, S, S.initial_unit(), cfg, log=quiet)
    assert r.baseline_score == pytest.approx(0.0)  # 互角の試合はゼロサム対称な適応度で 0


def test_compare_tactics_with_swap():
    good = S.decode([TARGET] * S.dim)
    report = compare_tactics(FakeRunner(), good, S.defaults(), matches=4, swap_sides=True, log=quiet)
    assert report["matches"] == 4 and report["wins"] == 4 and report["losses"] == 0
    assert [m["swapped"] for m in report["per_match"]] == [False, True, False, True]
    assert all(m["elapsed_sim_time"] == 45.0 and m["samples"] == 100 for m in report["per_match"])
    assert report["mean_attack_ratio"] > 0.5 and report["mean_fitness"] > 0
    flat = compare_tactics(FakeRunner(), S.defaults(), S.defaults(), matches=2, log=quiet)
    assert flat["draws"] == 2
    with pytest.raises(ValueError):
        compare_tactics(FakeRunner(), good, good, matches=0)


def test_config_validation():
    with pytest.raises(ValueError):
        TacticsOptimizerConfig(opponent_mode="x")
    with pytest.raises(ValueError):
        MatchConfig(players_per_team=12)
    with pytest.raises(ValueError):
        MatchConfig(proxy_mode="x")
    with pytest.raises(ValueError):
        MatchConfig(match_duration_s=float("nan"))


def test_cli_parsing():
    p = build_parser()
    a = p.parse_args(["optimize", "--generations", "3", "--popsize", "6", "--opponent-mode", "selfplay", "--swap-sides",
                      "--players", "11", "--duration", "60", "--no-fat-proxy", "--proxy-mode", "direct",
                      "--init-mode", "random", "--restarts", "1", "--stagnation-gens", "2", "--out-dir", "o"])
    assert (a.command, a.generations, a.popsize, a.opponent_mode, a.swap_sides, a.players, a.duration) == (
        "optimize", 3, 6, "selfplay", True, 11, 60.0)
    assert a.no_fat_proxy and a.proxy_mode == "direct" and a.restarts == 1
    c = p.parse_args(["compare", "--matches", "4", "--no-swap-sides", "--out", "r.json"])
    assert (c.command, c.matches, c.swap_sides) == ("compare", 4, False) and c.left_params is None
    assert p.parse_args(["compare"]).swap_sides is True
    with pytest.raises(SystemExit):
        p.parse_args([])


def test_server_runner_build_command(tmp_path):
    cfg = MatchConfig(agent_cmd=["agent"], host="h")
    cmd = ServerMatchRunner(cfg).build_command("T", 3, tmp_path / "p.json", 4000)
    assert cmd[:1] == ["agent"] and "--fat-proxy" in cmd and cmd[cmd.index("--port") + 1] == "4000"
    assert "--tactics-params" in cmd and "--soccer" in cmd
    plain = ServerMatchRunner(MatchConfig(agent_cmd=["agent"], fat_proxy=False)).build_command("T", 1, tmp_path / "p.json", 1)
    assert "--fat-proxy" not in plain


def test_monitor_timeout_does_not_score_partial_match(monkeypatch):
    class InterruptedMonitor:
        tracker = SimpleNamespace(
            time=1.0, score_left=0, score_right=0, play_mode="PlayOn",
            ball_position=lambda: (1.0, 2.0, 0.042),
        )

        def set_ball(self, pos):
            pass

        def set_play_mode(self, mode):
            pass

        def poll(self, timeout):
            if self.tracker.time > 1.0:
                raise TimeoutError("no monitor message received")
            self.tracker.time = 2.0
            return self.tracker

    runner = ServerMatchRunner()
    monkeypatch.setattr(runner, "_wait_sim", lambda *_: None)
    with pytest.raises(TimeoutError, match="no monitor message received"):
        runner._play(InterruptedMonitor(), None, nullcontext())


def test_repeats_average_more_matches_per_evaluation():
    runner = FakeRunner()
    cfg = TacticsOptimizerConfig(generations=2, popsize=4, swap_sides=True, repeats=3)
    result = optimize_tactics(runner, S, S.initial_unit(), cfg, log=quiet)
    assert result.matches == result.evaluations * 6 == runner.calls
    with pytest.raises(ValueError):
        TacticsOptimizerConfig(repeats=0)


class CrashingRunner(FakeRunner):
    """`crash_at` 回目の試合でサーバーが落ちたように例外を投げる。"""

    def __init__(self, crash_at):
        super().__init__()
        self.crash_at = crash_at

    def run_match(self, left, right):
        if self.calls + 1 == self.crash_at:
            self.crash_at = None
            raise ConnectionError("monitor connection closed by server")
        return super().run_match(left, right)


def test_resume_continues_from_checkpoint_like_an_uninterrupted_run(tmp_path):
    cfg = dict(generations=4, popsize=4, seed=5, swap_sides=True, restarts=1)
    full = optimize_tactics(FakeRunner(), S, S.initial_unit(),
                            TacticsOptimizerConfig(**cfg, output_dir=tmp_path / "full"), log=quiet)

    out = tmp_path / "resumed"
    with pytest.raises(ConnectionError):  # 2 ラン目の途中（ベースライン 2 試合 + 4 世代 × 8 試合 + 3 試合目）で落ちる
        optimize_tactics(CrashingRunner(crash_at=2 + 4 * 8 + 3), S, S.initial_unit(),
                         TacticsOptimizerConfig(**cfg, output_dir=out), log=quiet)
    # チェックポイント保存前に落ちた世代の記録と best_params.json の更新が残っている状態を作る
    with open(out / "generations.jsonl", "a", encoding="utf-8") as f:
        f.write(json.dumps({"event": "generation", "run": 1, "gen": 0, "lost": True}) + "\n")
    S.save_params(out / "best_params.json", S.decode([0.0] * S.dim))
    resumed = optimize_tactics(FakeRunner(), S, S.initial_unit(),
                               TacticsOptimizerConfig(**cfg, output_dir=out, resume=True), log=quiet)

    assert resumed.best_params == pytest.approx(full.best_params)
    assert S.load_params(out / "best_params.json") == pytest.approx(full.best_params)
    assert not any(r.get("lost") for r in logs(out))
    assert (resumed.generations, resumed.runs, resumed.stopped_by) == (full.generations, full.runs, full.stopped_by)
    assert resumed.matches == full.matches  # 落ちた世代の試合は数えずにやり直す
    events = [r["event"] for r in logs(out)]
    assert events.count("resume") == 1 and events.count("baseline") == 1
    assert events.count("generation") == full.generations


def test_resume_rejects_missing_or_mismatched_checkpoint(tmp_path):
    with pytest.raises(ValueError, match="no checkpoint"):
        optimize_tactics(FakeRunner(), S, S.initial_unit(),
                         TacticsOptimizerConfig(generations=1, popsize=4, output_dir=tmp_path, resume=True), log=quiet)
    optimize_tactics(FakeRunner(), S, S.initial_unit(),
                     TacticsOptimizerConfig(generations=1, popsize=4, output_dir=tmp_path), log=quiet)
    with pytest.raises(ValueError, match="differ.*repeats"):
        optimize_tactics(FakeRunner(), S, S.initial_unit(),
                         TacticsOptimizerConfig(generations=2, popsize=4, repeats=2, output_dir=tmp_path, resume=True),
                         log=quiet)
    with pytest.raises(ValueError, match="differ.*match"):  # 試合時間などの試合条件の変更も拒否する
        optimize_tactics(FakeRunner(), S, S.initial_unit(),
                         TacticsOptimizerConfig(generations=2, popsize=4, output_dir=tmp_path, resume=True,
                                                match_settings={"duration": 180.0}),
                         log=quiet)
    with pytest.raises(ValueError, match="differ.*baseline"):  # --init-params によるベースラインの変更も拒否する
        optimize_tactics(FakeRunner(), S, S.initial_unit(),
                         TacticsOptimizerConfig(generations=2, popsize=4, output_dir=tmp_path, resume=True),
                         baseline_params={**S.defaults(), "passMaxDistance": 10.0}, log=quiet)
    with pytest.raises(ValueError):
        TacticsOptimizerConfig(resume=True)


def test_recovering_runner_restarts_server_and_retries_the_match():
    inner = CrashingRunner(crash_at=1)
    restarts = []
    runner = RecoveringMatchRunner(inner, lambda: restarts.append(1), max_retries=2, log=quiet)
    assert runner.run_match(S.defaults(), S.defaults()).samples == 100
    assert restarts == [1] and runner.restarts == 1

    class AlwaysFails:
        def run_match(self, left, right):
            raise TimeoutError("simulation clock stopped advancing")

    failing = RecoveringMatchRunner(AlwaysFails(), lambda: restarts.append(1), max_retries=2, log=quiet)
    with pytest.raises(TimeoutError):
        failing.run_match(S.defaults(), S.defaults())
    assert failing.restarts == 2

    class BadParams:
        def run_match(self, left, right):
            raise ValueError("invalid parameters")

    with pytest.raises(ValueError):  # 設定ミスはサーバーを再起動しても直らないのでやり直さない
        RecoveringMatchRunner(BadParams(), lambda: pytest.fail("must not restart"), log=quiet).run_match({}, {})
    with pytest.raises(ValueError):
        RecoveringMatchRunner(inner, lambda: None, max_retries=0)


def test_recovering_runner_counts_a_failed_restart_as_an_attempt():
    outcomes = iter([TimeoutError("server did not become ready"), None])

    def flaky_restart():
        exc = next(outcomes)
        if exc is not None:
            raise exc

    runner = RecoveringMatchRunner(CrashingRunner(crash_at=1), flaky_restart, max_retries=2, log=quiet)
    assert runner.run_match(S.defaults(), S.defaults()).samples == 100  # 1 回目の再起動失敗で止まらない
    assert runner.restarts == 2

    def never_ready():
        raise TimeoutError("server did not become ready")

    with pytest.raises(TimeoutError):
        RecoveringMatchRunner(CrashingRunner(crash_at=1), never_ready, max_retries=2, log=quiet).run_match({}, {})


def test_command_server_restarter_waits_until_monitor_is_ready():
    calls, probes = [], iter([False, False, True])
    restart = command_server_restarter(
        ["make", "server-fast-detached"], "h", 3200,
        run=lambda cmd, **kw: calls.append((cmd, kw["check"])), ready=lambda h, p: next(probes), sleep=lambda _: None,
    )
    restart()
    assert calls == [(["make", "server-fast-detached"], True)]
    never = command_server_restarter(["x"], "h", 1, timeout=0.0, run=lambda *a, **k: None,
                                     ready=lambda h, p: False, sleep=lambda _: None)
    with pytest.raises(TimeoutError):
        never()

    def failing_run(cmd, **kw):
        raise subprocess.CalledProcessError(2, cmd)

    broken = command_server_restarter(["make", "server-fast-detached"], "h", 1, run=failing_run)
    with pytest.raises(RuntimeError, match="exit code 2: make server-fast-detached"):
        broken()


def test_cli_recovery_options_wrap_the_runner():
    from tactics.run_tactics import _runner

    p = build_parser()
    a = p.parse_args(["optimize", "--repeats", "2", "--resume", "--restart-server-cmd", "make server-fast-detached",
                      "--match-retries", "3"])
    assert (a.repeats, a.resume, a.match_retries) == (2, True, 3)
    wrapped = _runner(a)
    assert isinstance(wrapped, RecoveringMatchRunner) and wrapped.max_retries == 3
    assert isinstance(_runner(p.parse_args(["compare"])), ServerMatchRunner)
    default = _runner(p.parse_args(["compare", "--restart-server-cmd", "make server-fast-detached"]))
    assert default.max_retries == 2
    with pytest.raises(ValueError, match="requires --restart-server-cmd"):  # 単独指定は復旧が無効なので拒否する
        _runner(p.parse_args(["compare", "--match-retries", "3"]))


def test_goal_restart_only_waits_for_clock_after_kickoff(monkeypatch):
    runner = ServerMatchRunner()
    monitor = Mock()
    monitor.wait_until.side_effect = lambda predicate, timeout: (
        predicate(SimpleNamespace(play_mode="BeforeKickOff"))
    )

    def wait_sim(*_):
        monitor.set_play_mode.assert_called_with("KickOff_Right")

    monkeypatch.setattr(runner, "_wait_sim", wait_sim)
    runner._restart(monitor, None, nullcontext(), "KickOff_Right")
    monitor.set_play_mode.assert_called_with("PlayOn")
