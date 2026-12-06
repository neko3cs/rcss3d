"""Issue #59 の評価の改善（起き上がりの両方向評価・外れ値の検出と保存・最良候補の確認再評価・タスク別の試行時間）のテスト。"""

import argparse
import json

import pytest

pytest.importorskip("cma")

from cmaes.cli_common import DEFAULT_EPISODE_SEC, episode_sec, open_pool, validate_args  # noqa: E402
from cmaes.evaluators import (  # noqa: E402
    ANOMALY_SCORE,
    AnomalyLimits,
    EpisodeEvaluator,
    EpisodeTrace,
    Evaluation,
    Sample,
    create_evaluator,
    detect_anomaly,
    score_walk,
    walk_should_stop,
)
from cmaes.optimizer import OptimizerConfig, confirm_seeds, generation_seed, optimize  # noqa: E402
from cmaes.parallel import EvaluatorPool  # noqa: E402
from cmaes.run_cmaes import build_parser  # noqa: E402
from cmaes.run_cmaes import main as run_main  # noqa: E402
from cmaes.seeds import initial_point  # noqa: E402
from cmaes.space import get_space  # noqa: E402
from cmaes.start import FALL_DIRECTIONS  # noqa: E402

STAND = 0.38
DT = 0.04  # モニターのフレーム間隔程度


class ScriptedRunner:
    """呼ばれるたびに `outcomes` を 1 つ返す（最後の 1 つは返し続ける）。`start` を記録する。"""

    def __init__(self, outcomes):
        self.outcomes, self.starts = list(outcomes), []

    def run(self, task, params, stop, episode_sec, start=None):
        self.starts.append(start)
        return self.outcomes.pop(0) if len(self.outcomes) > 1 else self.outcomes[0]


def walk(speed=0.5, sec=4.0, ball=None):
    """一定速度で前進する観測列。"""
    n = int(round(sec / DT))
    return EpisodeTrace(tuple(Sample(i * DT, (-3.0 + speed * i * DT, 0.0, STAND), 0.0, ball) for i in range(n + 1)), sec)


def with_jump(trace, index, dx):
    """`index` 番目以降のサンプルの選手を x 方向へ `dx` ずらす（瞬間移動）。"""
    samples = [s if i < index else Sample(s.t, (s.agent[0] + dx, s.agent[1], s.agent[2]), s.yaw_deg, s.ball)
               for i, s in enumerate(trace.samples)]
    return EpisodeTrace(tuple(samples), trace.episode_sec)


# ---- 起き上がりの両方向評価 -------------------------------------------------------------------
def test_getup_alternates_fall_direction_per_trial_and_seed_parity_sets_the_first():
    runner = ScriptedRunner([walk()])
    ev = create_evaluator("getup", runner, 5.0, episodes=4)

    ev.evaluate({}, seed=10)
    assert [s.fall for s in runner.starts] == ["front", "back", "front", "back"]
    runner.starts.clear()
    ev.evaluate({}, seed=11)
    assert [s.fall for s in runner.starts] == ["back", "front", "back", "front"]
    assert ev.fall_directions == FALL_DIRECTIONS == ("front", "back")


def test_single_trial_getup_alternates_with_consecutive_seeds_and_keeps_start_position():
    runner = ScriptedRunner([walk()])
    ev = create_evaluator("getup", runner, 5.0)
    for seed in range(4):
        ev.evaluate({}, seed=seed)
    assert [s.fall for s in runner.starts] == ["front", "back", "front", "back"]
    assert all(s.xy == (-3.0, 0.0) for s in runner.starts)


def test_walk_and_kick_do_not_set_fall_direction_and_unknown_direction_is_rejected():
    runner = ScriptedRunner([walk()])
    create_evaluator("walk", runner, 5.0, episodes=2).evaluate({}, seed=1)
    assert runner.starts == [None, None]
    with pytest.raises(ValueError):
        EpisodeEvaluator("getup", runner, 5.0, score_walk, walk_should_stop, fall_directions=("left",))


# ---- あり得ない観測（外れ値）の検出 -------------------------------------------------------------
def test_plausible_walk_and_kick_are_not_anomalies():
    assert detect_anomaly(walk(0.8)) is None
    kicked = EpisodeTrace(
        tuple(Sample(i * DT, (-0.17, 0.08, STAND), 0.0, (min(i, 10) * 8.0 * DT, 0.0, 0.042)) for i in range(50)), 2.0
    )  # ボールが 8 m/s で 0.4 s 転がる
    assert detect_anomaly(kicked) is None
    assert detect_anomaly(EpisodeTrace((), 1.0)) is None


def test_teleport_and_implausible_ball_or_mean_speed_are_anomalies():
    assert "agent speed" in detect_anomaly(with_jump(walk(), 20, 1.0))
    ball_jump = EpisodeTrace((Sample(0.0, (0, 0, STAND), 0.0, (0, 0, 0.04)), Sample(DT, (0, 0, STAND), 0.0, (5, 0, 0.04))), 1.0)
    assert "ball speed" in detect_anomaly(ball_jump)
    frozen_time = EpisodeTrace((Sample(1.0, (0, 0, STAND)), Sample(1.0, (0.5, 0, STAND))), 1.0)
    assert "without time advancing" in detect_anomaly(frozen_time)
    assert "mean speed" in detect_anomaly(walk(speed=2.0))  # 瞬間速度は上限内だが平均 2 m/s は NAO にあり得ない
    assert detect_anomaly(walk(speed=2.0, sec=0.5)) is None  # 短すぎる試行は平均速度で判定しない


def test_clock_stuck_while_walking_is_an_anomaly():
    # t=0.0 のまま 1 ステップ 0.2 m（jump_m 以下）ずつ歩き続ける: ステップ単位では通過するが、時刻が進まない試行は外れ値
    stuck = EpisodeTrace(tuple(Sample(0.0, (-3.0 + 0.2 * i, 0.0, STAND)) for i in range(60)), 15.0)
    assert "without time advancing" in detect_anomaly(stuck)
    standing = EpisodeTrace(tuple(Sample(5.0, (0.0, 0.0, STAND)) for _ in range(5)), 15.0)
    assert "time did not advance" in detect_anomaly(standing)
    partly = EpisodeTrace((*walk(0.8, ).samples[:10], *(Sample(walk(0.8).samples[9].t, (5.0 + 0.2 * i, 0.0, STAND)) for i in range(10))), 5.0)
    assert "without time advancing" in detect_anomaly(partly)
    assert detect_anomaly(EpisodeTrace((Sample(3.0, (0, 0, STAND)),), 1.0)) is None  # 1 サンプルだけなら判定しない


def test_anomaly_limits_validation():
    for kwargs in ({"agent_speed": 0.0}, {"ball_speed": float("inf")}, {"min_mean_sec": -1.0}):
        with pytest.raises(ValueError):
            AnomalyLimits(**kwargs)


def test_anomalous_trial_is_retried_and_its_trace_is_saved(tmp_path):
    logs = []
    runner = ScriptedRunner([with_jump(walk(), 10, 2.0), walk(0.5)])
    ev = create_evaluator("walk", runner, 4.0, anomaly_dir=tmp_path / "anomalies")
    ev._log = logs.append

    result = ev.evaluate({"stepPeriod": 0.3}, seed=1)

    assert len(runner.starts) == 2
    assert result.score == pytest.approx(score_walk(walk(0.5)).score) and result.metrics["anomalies"] == 1
    [saved] = list((tmp_path / "anomalies").glob("walk_*.json"))
    record = json.loads(saved.read_text(encoding="utf-8"))
    assert "agent speed" in record["reason"] and record["params"] == {"stepPeriod": 0.3}
    assert len(record["samples"]) == len(walk().samples) and record["samples"][0]["agent"] == [-3.0, 0.0, STAND]
    assert any("[anomaly]" in line and str(saved) in line for line in logs)


def test_trials_that_stay_anomalous_are_excluded_and_all_anomalous_gets_lowest_score():
    bad, good = with_jump(walk(), 10, 2.0), walk(0.5)
    quiet = {"anomaly_retries": 1}

    runner = ScriptedRunner([bad, bad, good])
    ev = EpisodeEvaluator("walk", runner, 4.0, score_walk, walk_should_stop, episodes=2, log=lambda _: None, **quiet)
    result = ev.evaluate({}, seed=1)
    assert result.metrics["episodes"] == 1 and result.metrics["anomalies"] == 2
    assert result.score == pytest.approx(score_walk(good).score)

    all_bad = EpisodeEvaluator("walk", ScriptedRunner([bad]), 4.0, score_walk, walk_should_stop, log=lambda _: None, **quiet)
    result = all_bad.evaluate({})
    assert result.score == ANOMALY_SCORE and result.metrics == {"anomaly": True, "anomalies": 2}
    with pytest.raises(ValueError):
        EpisodeEvaluator("walk", runner, 4.0, score_walk, walk_should_stop, anomaly_retries=-1)


def test_anomaly_detection_can_be_disabled_and_nothing_is_saved_without_directory(tmp_path, monkeypatch):
    monkeypatch.chdir(tmp_path)
    bad = with_jump(walk(), 10, 2.0)
    runner = ScriptedRunner([bad])
    result = create_evaluator("walk", runner, 4.0, anomaly_limits=None).evaluate({})
    assert len(runner.starts) == 1 and "anomalies" not in result.metrics
    create_evaluator("walk", ScriptedRunner([bad]), 4.0).evaluate({})
    assert not any(tmp_path.iterdir())


# ---- タスク別の試行時間と CLI -------------------------------------------------------------------
def test_episode_sec_defaults_per_task_and_explicit_value_wins():
    args = build_parser().parse_args(["--task", "kick"])
    assert args.episode_sec is None and episode_sec(args, "kick") == DEFAULT_EPISODE_SEC["kick"] == 10.0
    assert episode_sec(args, "walk") == 15.0 and episode_sec(args, "getup") == 15.0
    assert episode_sec(build_parser().parse_args(["--task", "kick", "--episode-sec", "6"]), "kick") == 6.0
    with pytest.raises(ValueError):
        validate_args(build_parser().parse_args(["--task", "kick", "--episode-sec", "0"]))


def test_open_pool_passes_anomaly_dir_and_task_episode_sec(tmp_path):
    args = argparse.Namespace(episode_sec=None, start_noise_xy=0.0, start_noise_yaw=0.0, team="CMAES", unum=2,
                              robot_type=None, agent_cmd=["dotnet", "x.dll"], host="localhost", agent_port=3100,
                              monitor_port=3200, servers=0, episode_retries=None)
    with open_pool(args, "kick", 1, anomaly_dir=tmp_path) as pool:
        [ev] = pool.evaluators
        assert ev.anomaly_dir == tmp_path and ev._episode_sec == 10.0


def test_confirm_evals_cli_option_and_validation(capsys):
    assert build_parser().parse_args(["--task", "walk"]).confirm_evals == 0
    assert build_parser().parse_args(["--task", "walk", "--confirm-evals", "3"]).confirm_evals == 3
    assert run_main(["--task", "walk", "--confirm-evals", "-1"]) == 2
    assert "--confirm-evals" in capsys.readouterr().err


# ---- 最良候補の確認再評価（--confirm-evals） ----------------------------------------------------
def quiet(_):
    pass


def read_log(out):
    return [json.loads(line) for line in (out / "generations.jsonl").read_text(encoding="utf-8").splitlines()]


class LuckyEvaluator:
    """世代内の評価では既定値以外が高く出るが、確認用シードで再評価すると既定値より悪い（運よく高く出た候補）。"""

    def __init__(self, space, seed=1):
        self.task, self.space, self.confirm = space.task, space, set(confirm_seeds(seed, 10))
        self.seeds = []

    def evaluate(self, params, seed=None):
        self.seeds.append(seed)
        defaults = self.space.defaults()
        if all(abs(params[k] - defaults[k]) < 1e-6 for k in defaults):
            return Evaluation(0.0)
        return Evaluation(-10.0 if seed in self.confirm else 5.0)


class QuadraticEvaluator:
    def __init__(self, space, target=0.7):
        self.task, self.space, self.target = space.task, space, target
        self.seeds = []

    def evaluate(self, params, seed=None):
        self.seeds.append(seed)
        return Evaluation(-sum((u - self.target) ** 2 for u in self.space.encode(params)))


def test_lucky_candidates_are_rejected_by_confirmation(tmp_path):
    space = get_space("kick")
    ev = LuckyEvaluator(space)
    cfg = OptimizerConfig(generations=3, popsize=4, seed=1, confirm_evals=3, output_dir=tmp_path)

    result = optimize(ev, space, initial_point(space), cfg, log=quiet)

    assert result.best_score == 0.0 and result.baseline_score == 0.0
    assert result.best_params == space.decode(space.encode(space.defaults()))
    confirms = [r for r in read_log(tmp_path) if r["event"] == "confirm"]
    assert confirms and not any(r["accepted"] for r in confirms)
    assert all(r["gen_best"] == 5.0 and r["confirm_mean"] == -10.0 for r in confirms)
    # 初期評価 + ベースライン確認 + 全世代 + 確認（全候補が同点なので pycma の停止条件で早く止まることがある）
    assert result.evaluations == 1 + 3 + result.generations * 4 + 3 * len(confirms)
    assert json.loads((tmp_path / "summary.json").read_text(encoding="utf-8"))["confirm_evals"] == 3


def test_confirmed_improvement_updates_best_with_the_confirmation_mean(tmp_path):
    space = get_space("walk")
    ev = QuadraticEvaluator(space)
    cfg = OptimizerConfig(generations=6, popsize=6, seed=2, confirm_evals=2, output_dir=tmp_path)

    result = optimize(ev, space, initial_point(space), cfg, log=quiet)

    log = read_log(tmp_path)
    baseline = log[0]
    assert baseline["event"] == "baseline" and len(baseline["confirm_scores"]) == 2
    assert baseline["score"] == pytest.approx(sum(baseline["confirm_scores"]) / 2) == pytest.approx(result.baseline_score)
    accepted = [r for r in log if r["event"] == "confirm" and r["accepted"]]
    assert accepted and result.best_score == pytest.approx(accepted[-1]["confirm_mean"])
    assert result.best_score > result.baseline_score
    assert json.loads((tmp_path / "best_params.json").read_text(encoding="utf-8")) == pytest.approx(accepted[-1]["params"])


def test_confirmation_uses_shared_seeds_distinct_from_generations_and_runs_on_the_pool():
    space = get_space("walk")
    evs = [QuadraticEvaluator(space), QuadraticEvaluator(space)]
    optimize(EvaluatorPool(evs), space, initial_point(space), OptimizerConfig(generations=3, popsize=4, seed=3,
             confirm_evals=4), log=quiet)
    seeds = [s for ev in evs for s in ev.seeds]
    gen_seeds = {3 * 1_000_000} | {generation_seed(3, 0, g) for g in range(3)}
    confirm = set(confirm_seeds(3, 4))
    assert confirm.isdisjoint(gen_seeds) and set(seeds) <= gen_seeds | confirm
    assert sum(s in confirm for s in seeds) % 4 == 0 and sum(s in confirm for s in seeds) >= 4
    assert all(ev.seeds for ev in evs)  # 確認再評価も含めて両方の評価器が使われる


def test_without_confirmation_behaviour_is_unchanged(tmp_path):
    space = get_space("walk")
    result = optimize(QuadraticEvaluator(space), space, initial_point(space),
                      OptimizerConfig(generations=2, popsize=4, seed=1, output_dir=tmp_path), log=quiet)
    assert result.evaluations == 1 + 2 * 4
    assert not any(r["event"] == "confirm" for r in read_log(tmp_path))
    with pytest.raises(ValueError):
        OptimizerConfig(confirm_evals=-1)
