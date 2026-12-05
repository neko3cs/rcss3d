import json
import subprocess
import sys
from pathlib import Path

import pytest

pytest.importorskip("cma")

from cmaes.evaluators import Evaluation  # noqa: E402
from cmaes.optimizer import OptimizerConfig, optimize  # noqa: E402
from cmaes.seeds import initial_point  # noqa: E402
from cmaes.space import get_space  # noqa: E402

TOOLS_DIR = Path(__file__).resolve().parents[2]


class QuadraticEvaluator:
    """単位空間で target に近いほど高スコアのダミー評価器（最大 0）。"""

    def __init__(self, space, target=0.7):
        self.task, self.space, self.target, self.calls = space.task, space, target, 0

    def evaluate(self, params, seed=None):
        self.calls += 1
        unit = self.space.encode(params)
        return Evaluation(-sum((u - self.target) ** 2 for u in unit), {"calls": self.calls})


class DecayingEvaluator:
    """呼ぶたびに必ずスコアが下がる評価器（1 ランの最良は最初の世代で決まり、以後は停滞する）。"""

    task = "walk"

    def __init__(self):
        self.calls = 0

    def evaluate(self, params, seed=None):
        self.calls += 1
        return Evaluation(-float(self.calls))


def quiet(_):
    pass


def read_log(out):
    return [json.loads(line) for line in (out / "generations.jsonl").read_text(encoding="utf-8").splitlines()]


def test_runs_several_generations_improves_and_writes_outputs(tmp_path):
    space = get_space("walk")
    ev = QuadraticEvaluator(space)
    cfg = OptimizerConfig(generations=15, popsize=8, sigma0=0.3, seed=3, output_dir=tmp_path)
    x0 = initial_point(space, "default")

    result = optimize(ev, space, x0, cfg, log=quiet)

    assert result.generations == 15 and result.runs == 1
    assert result.evaluations == 1 + 15 * 8  # ベースライン + 全世代
    assert result.best_score > result.baseline_score
    assert result.improvement > 0

    records = read_log(tmp_path)
    assert records[0]["event"] == "baseline"
    gens = [r for r in records if r["event"] == "generation"]
    assert len(gens) == 15 and [g["gen"] for g in gens] == list(range(15))
    assert all(g["popsize"] == 8 for g in gens)
    assert gens[-1]["best_so_far"] == pytest.approx(result.best_score)
    assert records[-1]["event"] == "result" and records[-1]["improvement"] == pytest.approx(result.improvement)

    best = space.load_json(tmp_path / "best_params.json")
    assert set(best) == set(space.names)
    assert ev.evaluate(best).score == pytest.approx(result.best_score)
    summary = json.loads((tmp_path / "summary.json").read_text(encoding="utf-8"))
    assert summary["task"] == "walk" and summary["best_score"] == pytest.approx(result.best_score)
    for name in ("generations.jsonl", "best_params.json", "summary.json"):
        assert b"\r" not in (tmp_path / name).read_bytes()


def test_best_never_worse_than_baseline_even_if_search_is_bad(tmp_path):
    space = get_space("kick")
    ev = QuadraticEvaluator(space, target=0.0)  # 既定値が最適に近い方向へは動かない評価
    result = optimize(
        ev, space, [1.0] * space.dim, OptimizerConfig(generations=2, popsize=4, seed=1, output_dir=tmp_path), log=quiet
    )
    assert result.best_score >= result.baseline_score


def test_stagnation_stops_run_early(tmp_path):
    ev = DecayingEvaluator()
    space = get_space("walk")
    cfg = OptimizerConfig(generations=50, popsize=4, stagnation_gens=3, seed=1, output_dir=tmp_path)

    result = optimize(ev, space, initial_point(space), cfg, log=quiet)

    assert result.stopped_by == ["stagnation"]
    assert result.generations == 4  # 1 世代目が当該ランの最良、続く 3 世代が停滞
    assert result.generations < 50


def test_ipop_restarts_double_population_and_restart_from_random_point(tmp_path):
    ev = DecayingEvaluator()
    space = get_space("walk")
    cfg = OptimizerConfig(generations=50, popsize=4, restarts=2, stagnation_gens=2, seed=5, output_dir=tmp_path)

    result = optimize(ev, space, initial_point(space), cfg, log=quiet)

    assert result.runs == 3 and result.stopped_by == ["stagnation"] * 3
    gens = [r for r in read_log(tmp_path) if r["event"] == "generation"]
    by_run = {run: {g["popsize"] for g in gens if g["run"] == run} for run in range(3)}
    assert by_run == {0: {4}, 1: {8}, 2: {16}}


def test_without_output_dir_nothing_is_written(tmp_path, monkeypatch):
    monkeypatch.chdir(tmp_path)
    space = get_space("getup")
    optimize(QuadraticEvaluator(space), space, initial_point(space), OptimizerConfig(generations=2, popsize=4), log=quiet)
    assert list(tmp_path.iterdir()) == []


def test_logs_baseline_comparison():
    lines = []
    space = get_space("walk")
    optimize(QuadraticEvaluator(space), space, initial_point(space), OptimizerConfig(generations=2, popsize=4), log=lines.append)
    assert lines[0].startswith("[baseline]")
    assert any(line.startswith("[result] baseline=") and "improvement" in line for line in lines)


def test_reproducible_with_same_seed():
    space = get_space("walk")

    def run():
        return optimize(
            QuadraticEvaluator(space), space, initial_point(space), OptimizerConfig(generations=3, popsize=6, seed=9), log=quiet
        )

    assert run().best_params == run().best_params


def test_config_validation():
    for kwargs in ({"generations": 0}, {"popsize": 1}, {"sigma0": 0.0}, {"restarts": -1}, {"stagnation_gens": -1}):
        with pytest.raises(ValueError):
            OptimizerConfig(**kwargs)


def test_x0_dimension_checked():
    space = get_space("walk")
    with pytest.raises(ValueError):
        optimize(QuadraticEvaluator(space), space, [0.5], OptimizerConfig(), log=quiet)


@pytest.mark.parametrize(
    "cmd,cwd",
    [
        ([sys.executable, "cmaes/run_cmaes.py", "--help"], TOOLS_DIR),
        ([sys.executable, "-m", "cmaes.run_cmaes", "--help"], TOOLS_DIR),
        ([sys.executable, str(TOOLS_DIR / "cmaes" / "run_cmaes.py"), "--help"], TOOLS_DIR.parent),
    ],
)
def test_cli_entrypoint_works_as_script_and_module(cmd, cwd):
    done = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, timeout=60)
    assert done.returncode == 0, done.stderr
    for option in ("--task", "--generations", "--restarts", "--stagnation-gens", "--init-mode", "--init-params", "--agent-port"):
        assert option in done.stdout


def test_cli_rejects_missing_init_params_file(tmp_path):
    done = subprocess.run(
        [sys.executable, "-m", "cmaes.run_cmaes", "--task", "walk", "--init-params", str(tmp_path / "missing.json")],
        cwd=TOOLS_DIR,
        capture_output=True,
        text=True,
        timeout=60,
    )
    assert done.returncode == 2
    assert "error" in done.stderr


class SeedRecordingEvaluator(QuadraticEvaluator):
    def __init__(self, space):
        super().__init__(space)
        self.seeds = []

    def evaluate(self, params, seed=None):
        self.seeds.append(seed)
        return super().evaluate(params)


def test_same_generation_shares_seed_and_generations_differ(tmp_path):
    space = get_space("walk")
    ev = SeedRecordingEvaluator(space)
    optimize(ev, space, initial_point(space), OptimizerConfig(generations=3, popsize=4, seed=2), log=quiet)
    baseline, *gens = ev.seeds
    groups = [gens[i * 4:(i + 1) * 4] for i in range(3)]
    assert all(len(set(g)) == 1 for g in groups)
    assert len({g[0] for g in groups} | {baseline}) == 4


def test_writes_mean_params_and_learning_curve(tmp_path):
    space = get_space("walk")
    cfg = OptimizerConfig(generations=4, popsize=6, restarts=1, seed=3, output_dir=tmp_path)
    result = optimize(QuadraticEvaluator(space), space, initial_point(space), cfg, log=quiet)

    assert len(result.mean_params) == 2
    for run in range(2):
        assert space.load_json(tmp_path / f"mean_params_run{run}.json") == pytest.approx(result.mean_params[run])
    rows = (tmp_path / "curve.csv").read_text(encoding="utf-8").splitlines()
    assert rows[0] == "run,gen,popsize,evaluations,gen_best,gen_mean,gen_std,best_so_far,sigma"
    assert len(rows) == 1 + 8
    assert [r.split(",")[:3] for r in rows[1:3]] == [["0", "0", "6"], ["0", "1", "6"]]
    assert rows[-1].split(",")[3] == str(result.evaluations)
    gens = [r for r in read_log(tmp_path) if r["event"] == "generation"]
    assert all({"gen_std", "gen_worst", "evaluations", "mean_params", "stale"} <= set(g) for g in gens)
    summary = json.loads((tmp_path / "summary.json").read_text(encoding="utf-8"))
    assert summary["episodes_per_eval"] == 1 and summary["servers"] == 1 and len(summary["mean_params"]) == 2


class NoisyBestEvaluator:
    """世代平均は下がり続けるが、毎世代 1 個体だけ過去最高を更新する評価器。"""

    task = "walk"

    def __init__(self):
        self.calls = 0

    def evaluate(self, params, seed=None):
        self.calls += 1
        return Evaluation(float(self.calls) if self.calls % 4 == 0 else -float(self.calls))


def test_mean_stagnation_ignores_lucky_single_scores(tmp_path):
    space = get_space("walk")
    by_best = optimize(NoisyBestEvaluator(), space, initial_point(space),
                       OptimizerConfig(generations=12, popsize=4, stagnation_gens=3), log=quiet)
    by_mean = optimize(NoisyBestEvaluator(), space, initial_point(space),
                       OptimizerConfig(generations=12, popsize=4, stagnation_gens=3, stagnation_metric="mean"), log=quiet)
    assert by_best.stopped_by == ["max_generations"] and by_best.generations == 12
    assert by_mean.stopped_by == ["stagnation"] and by_mean.generations == 4


def test_min_sigma_stops_run():
    space = get_space("walk")
    result = optimize(QuadraticEvaluator(space), space, initial_point(space),
                      OptimizerConfig(generations=50, popsize=6, sigma0=0.3, min_sigma=0.5), log=quiet)
    assert result.stopped_by == ["sigma_converged"] and result.generations == 1


def test_pool_spreads_generation_over_evaluators(tmp_path):
    from cmaes.parallel import EvaluatorPool

    space = get_space("walk")
    evs = [QuadraticEvaluator(space) for _ in range(3)]
    result = optimize(EvaluatorPool(evs), space, initial_point(space),
                      OptimizerConfig(generations=3, popsize=9, seed=4, output_dir=tmp_path), log=quiet)
    assert sum(ev.calls for ev in evs) == result.evaluations == 1 + 27
    assert all(ev.calls > 0 for ev in evs)
    assert json.loads((tmp_path / "summary.json").read_text(encoding="utf-8"))["servers"] == 3


@pytest.mark.parametrize("kwargs", [{"stagnation_metric": "median"}, {"min_sigma": -0.1}])
def test_new_config_validation(kwargs):
    with pytest.raises(ValueError):
        OptimizerConfig(**kwargs)
