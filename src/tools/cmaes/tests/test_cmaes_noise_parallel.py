"""複数試行平均・初期配置のばらつき・並列評価・サーバー復旧・再評価 CLI のテスト（サーバーなし）。"""

import argparse
import json
import random
import subprocess
import sys
import threading
import time
from pathlib import Path

import pytest

from cmaes.cli_common import open_pool, validate_args
from cmaes.evaluators import EpisodeTrace, Evaluation, Sample, average_evaluations, create_evaluator
from cmaes.parallel import EvaluatorPool, RecoveringRunner
from cmaes.reeval_cmaes import format_table, load_candidates, parse_candidate, reevaluate, summarize
from cmaes.space import get_space
from cmaes.start import StartNoise, StartPose, default_start
from rl.server_pool import FastServerPool

TOOLS_DIR = Path(__file__).resolve().parents[2]
STAND = 0.38


def walk_trace(forward=1.0):
    # 外れ値の判定（平均速度 1.5 m/s 以下）にかからないよう 10 s かけて進む
    return EpisodeTrace((Sample(0.0, (-3.0, 0.0, STAND)), Sample(10.0, (-3.0 + forward, 0.0, STAND))), 10.0)


class ScriptedRunner:
    """呼ばれるたびに `outcomes` を 1 つ返す（例外なら送出）。`start` を記録する。"""

    def __init__(self, outcomes):
        self.outcomes, self.starts = list(outcomes), []

    def run(self, task, params, stop, episode_sec, start=None):
        self.starts.append(start)
        outcome = self.outcomes.pop(0) if len(self.outcomes) > 1 else self.outcomes[0]
        if isinstance(outcome, Exception):
            raise outcome
        return outcome


# ---- 初期配置のばらつき ----------------------------------------------------------------
def test_start_noise_stays_within_bounds_and_keeps_ball():
    noise = StartNoise(xy_m=0.05, yaw_deg=5.0)
    base = default_start("kick")
    rng = random.Random(1)
    poses = [noise.sample("kick", rng) for _ in range(200)]
    assert all(abs(p.xy[0] - base.xy[0]) <= 0.05 and abs(p.xy[1] - base.xy[1]) <= 0.05 for p in poses)
    assert all(abs(p.yaw_deg - base.yaw_deg) <= 5.0 and p.ball == base.ball for p in poses)
    assert len({p.xy for p in poses}) > 100


def test_start_noise_validation_and_activity():
    assert not StartNoise().active and StartNoise(yaw_deg=1.0).active
    for kwargs in ({"xy_m": -0.1}, {"yaw_deg": float("nan")}):
        with pytest.raises(ValueError):
            StartNoise(**kwargs)
    with pytest.raises(ValueError):
        default_start("jump")


# ---- 複数試行の平均 --------------------------------------------------------------------
def test_average_evaluations_means_scores_and_metrics():
    avg = average_evaluations(
        [Evaluation(1.0, {"forward": 2.0, "fell": True, "t_fall": None}), Evaluation(3.0, {"forward": 4.0, "fell": False, "t_fall": 5.0})]
    )
    assert avg.score == 2.0
    assert avg.metrics["forward"] == 3.0 and avg.metrics["fell"] == 0.5 and avg.metrics["t_fall"] == 5.0
    assert avg.metrics["episodes"] == 2 and avg.metrics["scores"] == [1.0, 3.0]
    assert avg.metrics["score_min"] == 1.0 and avg.metrics["score_max"] == 3.0
    assert avg.metrics["score_std"] == pytest.approx(2**0.5)
    with pytest.raises(ValueError):
        average_evaluations([])


def test_evaluator_averages_episodes_with_seeded_starts():
    runner = ScriptedRunner([walk_trace(1.0), walk_trace(3.0)])
    ev = create_evaluator("walk", runner, 1.0, episodes=2, start_noise=StartNoise(xy_m=0.1, yaw_deg=3.0))

    result = ev.evaluate({}, seed=7)

    assert result.score == pytest.approx(2.0) and result.metrics["episodes"] == 2
    first = runner.starts
    runner.starts = []
    ev.evaluate({}, seed=7)
    assert runner.starts == first and all(isinstance(s, StartPose) for s in first)  # 同じシードは同じ初期配置列
    runner.starts = []
    ev.evaluate({}, seed=8)
    assert runner.starts != first


def test_evaluator_without_noise_keeps_single_episode_result_and_default_start():
    runner = ScriptedRunner([walk_trace(1.0)])
    ev = create_evaluator("walk", runner, 1.0, start_noise=StartNoise())
    result = ev.evaluate({}, seed=3)
    assert runner.starts == [None] and "episodes" not in result.metrics and ev.start_noise is None
    with pytest.raises(ValueError):
        create_evaluator("walk", runner, 1.0, episodes=0)


# ---- 並列評価 ----------------------------------------------------------------------------
class SlowEvaluator:
    task = "walk"

    def __init__(self, name, log):
        self.name, self.log = name, log

    def evaluate(self, params, seed=None):
        self.log.append((self.name, threading.get_ident()))
        time.sleep(0.02)
        return Evaluation(params["x"] * 10 + (seed or 0))


def test_pool_runs_jobs_on_all_evaluators_and_keeps_order():
    log = []
    pool = EvaluatorPool([SlowEvaluator("a", log), SlowEvaluator("b", log), SlowEvaluator("c", log)])
    results = pool.evaluate_batch([{"x": float(i)} for i in range(9)], seed=1)
    assert [r.score for r in results] == [i * 10 + 1 for i in range(9)]
    assert {name for name, _ in log} == {"a", "b", "c"} and pool.size == 3 and pool.episodes == 1


def test_pool_propagates_errors_and_validates_evaluators():
    class Broken:
        task = "walk"

        def evaluate(self, params, seed=None):
            raise RuntimeError("boom")

    with pytest.raises(RuntimeError):
        EvaluatorPool([Broken(), Broken()]).evaluate_batch([{}, {}], None)
    with pytest.raises(ValueError):
        EvaluatorPool([])

    class Kick(Broken):
        task = "kick"

    with pytest.raises(ValueError):
        EvaluatorPool([Broken(), Kick()])


# ---- サーバー復旧 -------------------------------------------------------------------------
def test_recovering_runner_restarts_after_errors_and_empty_traces():
    restarts = []
    inner = ScriptedRunner([ConnectionError("closed"), EpisodeTrace((), 1.0), walk_trace()])
    runner = RecoveringRunner(inner, lambda: restarts.append(1), max_retries=2, log=lambda _: None)
    assert runner.run("walk", {}, lambda s: False, 1.0).samples
    assert runner.restarts == 2 and len(restarts) == 2


def test_recovering_runner_returns_empty_trace_or_raises_after_retries():
    empty = RecoveringRunner(ScriptedRunner([EpisodeTrace((), 1.0)]), lambda: None, 1, log=lambda _: None)
    assert empty.run("walk", {}, lambda s: False, 1.0).samples == ()

    def fail_restart():
        raise RuntimeError("docker failed")

    failing = RecoveringRunner(ScriptedRunner([TimeoutError("t1")]), fail_restart, 2, log=lambda _: None)
    with pytest.raises(RuntimeError, match="docker failed"):
        failing.run("walk", {}, lambda s: False, 1.0)
    assert failing.restarts == 2
    with pytest.raises(ValueError):
        RecoveringRunner(ScriptedRunner([]), lambda: None, 0)


def test_server_pool_restart_recreates_container_and_wraps_docker_errors(tmp_path):
    script = tmp_path / "fast.rb"
    script.write_text("")
    calls, waits = [], []

    def run(cmd):
        calls.append(cmd)
        if "run" in cmd and calls_fail:
            raise subprocess.CalledProcessError(125, cmd)
        return subprocess.CompletedProcess(cmd, 0)

    calls_fail = False
    pool = FastServerPool(2, base_agent_port=3110, base_monitor_port=3210, fast_script=script, name_prefix="t",
                          runner=run, waiter=lambda h, p, t: waits.append(p))
    pool.restart(1)
    assert calls[0][-3:] == ["rm", "-f", "t-1"] and "run" in calls[1] and waits == [3111, 3211]
    assert pool.container_names == ["t-0", "t-1"] and pool._started == ["t-1"]
    calls_fail = True
    with pytest.raises(RuntimeError, match="t-0"):
        pool.restart(0)
    with pytest.raises(IndexError):
        pool.restart(2)


# ---- 並列サーバーの組み立て -----------------------------------------------------------------
def cli_args(**overrides):
    base = dict(episode_sec=5.0, start_noise_xy=0.0, start_noise_yaw=0.0, team="CMAES", unum=2, robot_type=None,
                agent_cmd=["dotnet", "x.dll"], host="localhost", agent_port=3100, monitor_port=3200, servers=0,
                base_agent_port=3110, base_monitor_port=3210, docker_image="img", episode_retries=None)
    return argparse.Namespace(**{**base, **overrides})


def test_open_pool_uses_existing_server_or_spawns_containers():
    with open_pool(cli_args(), "walk", episodes=3) as pool:
        assert pool.size == 1 and pool.episodes == 3

    created = []

    class FakeServers:
        host = "127.0.0.1"

        def __init__(self, count, **kw):
            self.count, self.kw, self.closed = count, kw, False
            self.endpoints = [(kw["base_agent_port"] + i, kw["base_monitor_port"] + i) for i in range(count)]
            self.container_names = [f"c{i}" for i in range(count)]
            created.append(self)

        def __enter__(self):
            return self

        def __exit__(self, *exc):
            self.closed = True

        def restart(self, index):
            pass

    with open_pool(cli_args(servers=3, episode_retries=1), "kick", 2, log=lambda _: None, pool_factory=FakeServers) as pool:
        assert pool.size == 3 and pool.task == "kick"
        runners = [ev._runner for ev in pool.evaluators]
        assert all(isinstance(r, RecoveringRunner) and r.max_retries == 1 for r in runners)
        assert [r.inner.agent_port for r in runners] == [3110, 3111, 3112]
        assert [r.inner.monitor_port for r in runners] == [3210, 3211, 3212]
    assert created[0].closed and created[0].kw["name_prefix"] == "rcss3d-cmaes"


def test_validate_args_rejects_bad_combinations():
    validate_args(cli_args(servers=2, episode_retries=3))
    for overrides in ({"servers": -1}, {"episode_retries": 2}, {"servers": 1, "episode_retries": 0}, {"start_noise_xy": -1.0}):
        with pytest.raises(ValueError):
            validate_args(cli_args(**overrides))


# ---- 再評価 --------------------------------------------------------------------------------
def test_parse_and_load_candidates(tmp_path):
    preset = tmp_path / "walk_type0.json"
    get_space("walk").save_json(preset, {"stepPeriod": get_space("walk").defaults()["stepPeriod"]})
    assert parse_candidate("default") == ("default", None)
    assert parse_candidate(f"new={preset}") == ("new", preset)
    assert parse_candidate(str(preset)) == ("walk_type0", preset)
    with pytest.raises(ValueError):
        parse_candidate("=x.json")
    candidates = load_candidates(get_space("walk"), ["default", str(preset)])
    assert [label for label, _ in candidates] == ["default", "walk_type0"]
    assert set(candidates[1][1]) == set(get_space("walk").names)
    with pytest.raises(ValueError):
        load_candidates(get_space("walk"), ["default", "default"])


class OffsetEvaluator:
    """スコア = params["offset"] + シードごとの共通ノイズ。対応のある差ならノイズが打ち消し合う。"""

    task = "walk"

    def evaluate(self, params, seed=None):
        noise = random.Random(seed).uniform(-5, 5)
        return Evaluation(params["offset"] + noise, {"fell": params["offset"] < 0})


def test_reevaluate_uses_common_seeds_and_paired_differences():
    pool = EvaluatorPool([OffsetEvaluator(), OffsetEvaluator()])
    cands = [("default", {"offset": 0.0}), ("better", {"offset": 0.5}), ("worse", {"offset": -0.5})]
    summary = reevaluate(pool, cands, episodes=10, seed=3)

    by = {c["label"]: c for c in summary["candidates"]}
    assert summary["baseline"] == "default" and "diff_vs_baseline" not in by["default"]
    assert by["better"]["diff_vs_baseline"]["mean"] == pytest.approx(0.5)
    assert by["better"]["diff_vs_baseline"]["significant"] is True
    assert by["worse"]["diff_vs_baseline"]["significant"] is False
    assert by["default"]["score"]["std"] > 1.0  # 試行ごとのばらつきは大きい
    assert by["worse"]["metrics"]["fell"] == 1.0 and by["default"]["episodes"] == 10
    table = format_table(summary)
    assert "better" in table and "(base)" in table and " *" in table


def test_summarize_single_episode_is_never_significant():
    results = {"a": [Evaluation(0.0)], "b": [Evaluation(1.0)]}
    summary = summarize([("a", {}), ("b", {})], results)
    assert summary["candidates"][1]["diff_vs_baseline"]["significant"] is False


@pytest.mark.parametrize("module", ["cmaes.run_cmaes", "cmaes.reeval_cmaes"])
def test_cli_help_lists_new_options(module):
    done = subprocess.run([sys.executable, "-m", module, "--help"], cwd=TOOLS_DIR, capture_output=True, text=True, timeout=60)
    assert done.returncode == 0, done.stderr
    for option in ("--servers", "--episode-retries", "--start-noise-xy", "--start-noise-yaw", "--base-agent-port"):
        assert option in done.stdout
    if module == "cmaes.run_cmaes":
        for option in ("--episodes-per-eval", "--stagnation-metric", "--min-sigma"):
            assert option in done.stdout
    else:
        for option in ("--candidate", "--episodes", "--output"):
            assert option in done.stdout


@pytest.mark.parametrize(
    "module,extra",
    [
        ("cmaes.run_cmaes", ["--episode-retries", "2"]),
        ("cmaes.run_cmaes", ["--episodes-per-eval", "0"]),
        ("cmaes.reeval_cmaes", ["--candidate", "default", "--episodes", "0"]),
        ("cmaes.reeval_cmaes", ["--candidate", "missing.json"]),
    ],
)
def test_cli_rejects_invalid_arguments(module, extra):
    done = subprocess.run([sys.executable, "-m", module, "--task", "walk", *extra], cwd=TOOLS_DIR,
                          capture_output=True, text=True, timeout=60)
    assert done.returncode == 2 and "error" in done.stderr


def test_reeval_output_is_json_serializable():
    pool = EvaluatorPool([OffsetEvaluator()])
    summary = reevaluate(pool, [("default", {"offset": 0.0}), ("b", {"offset": 1.0})], episodes=3, seed=1)
    assert json.loads(json.dumps(summary))["candidates"][1]["label"] == "b"
