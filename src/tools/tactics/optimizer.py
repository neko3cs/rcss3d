"""戦術パラメータの CMA-ES 自己対戦最適化と、2 パラメータの比較検証。

- 適応度は候補（左）対 相手の試合の `evaluate_match`。`swap_sides` なら左右を入れ替えた試合も行い平均する。
- `opponent_mode="fixed"`: 相手はベースライン固定。`"selfplay"`: 世代の最良スコアが正（互角 0 や劣位では更新しない）なら、その個体を次世代の相手（チャンピオン）へ更新する。
  selfplay では相手が変わるためスコアは世代間で比較できず、`best_params` は最後に相手を上回ったチャンピオンになる。
- 成果物は `src/tools/cmaes/optimizer.py` と同形式（`generations.jsonl` / `best_params.json` / `summary.json`）。
"""

from __future__ import annotations

import json
import math
import random
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Mapping

from .evaluator import FitnessWeights, MatchMetrics, aggregate_metrics, evaluate_match, invert_metrics
from .match_runner import MatchRunner
from .space import TacticsParameterSpace

GENERATIONS_LOG = "generations.jsonl"
BEST_PARAMS = "best_params.json"
SUMMARY = "summary.json"
IMPROVEMENT_EPS = 1e-9
OPPONENT_MODES = ("fixed", "selfplay")


@dataclass(frozen=True)
class TacticsOptimizerConfig:
    generations: int = 20
    popsize: int | None = None
    sigma0: float = 0.3
    restarts: int = 0
    stagnation_gens: int = 0
    seed: int = 1
    opponent_mode: str = "fixed"
    swap_sides: bool = False
    output_dir: Path | None = None

    def __post_init__(self) -> None:
        if self.generations < 1:
            raise ValueError("generations must be >= 1")
        if self.popsize is not None and self.popsize < 2:
            raise ValueError("popsize must be >= 2")
        if not (self.sigma0 > 0 and math.isfinite(self.sigma0)):
            raise ValueError("sigma0 must be positive")
        if self.restarts < 0 or self.stagnation_gens < 0:
            raise ValueError("restarts and stagnation_gens must be >= 0")
        if self.opponent_mode not in OPPONENT_MODES:
            raise ValueError(f"opponent_mode must be one of {OPPONENT_MODES}")


@dataclass
class TacticsOptimizationResult:
    best_params: dict[str, float]
    best_score: float
    baseline_score: float
    runs: int = 1
    generations: int = 0
    evaluations: int = 0
    matches: int = 0
    opponent_updates: int = 0
    stopped_by: list[str] = field(default_factory=list)

    @property
    def improvement(self) -> float:
        return self.best_score - self.baseline_score


def _import_cma():
    try:
        import cma
    except ImportError as exc:  # pragma: no cover - 環境依存
        raise RuntimeError(
            "pycma is required: run with `uv run --project src/tools --group cmaes ...` (or pip install 'cma>=4')"
        ) from exc
    return cma


def _play(runner: MatchRunner, cand: Mapping[str, float], opp: Mapping[str, float], swapped: bool) -> MatchMetrics:
    """候補視点のメトリクス。`swapped` なら候補を右に置いて反転する。"""
    if swapped:
        return invert_metrics(runner.run_match(opp, cand))
    return runner.run_match(cand, opp)


def optimize_tactics(
    runner: MatchRunner,
    space: TacticsParameterSpace,
    x0: list[float],
    config: TacticsOptimizerConfig = TacticsOptimizerConfig(),
    baseline_params: dict[str, float] | None = None,
    weights: FitnessWeights = FitnessWeights(),
    log: Callable[[str], None] = print,
) -> TacticsOptimizationResult:
    cma = _import_cma()
    if len(x0) != space.dim:
        raise ValueError(f"x0 must have {space.dim} values")
    baseline = {**space.defaults(), **(baseline_params or {})}
    space.validate_params(baseline)
    out = config.output_dir
    jsonl = None
    if out is not None:
        out.mkdir(parents=True, exist_ok=True)
        jsonl = open(out / GENERATIONS_LOG, "w", encoding="utf-8", newline="\n")

    def write(record: dict) -> None:
        if jsonl is not None:
            jsonl.write(json.dumps(record) + "\n")
            jsonl.flush()

    stats = {"evaluations": 0, "matches": 0}
    opponent = dict(baseline)

    def score_of(params: Mapping[str, float]) -> float:
        stats["evaluations"] += 1
        sides = (False, True) if config.swap_sides else (False,)
        scores = []
        for swapped in sides:
            stats["matches"] += 1
            scores.append(evaluate_match(_play(runner, params, opponent, swapped), weights))
        return sum(scores) / len(scores)

    try:
        baseline_score = score_of(baseline)
        log(f"[baseline] score={baseline_score:.4f}")
        write({"event": "baseline", "score": baseline_score, "params": baseline})
        best_score, best_unit = baseline_score, space.encode(baseline)
        if out is not None:
            space.save_params(out / BEST_PARAMS, space.decode(best_unit))

        rng = random.Random(config.seed)
        result = TacticsOptimizationResult(space.decode(best_unit), best_score, baseline_score, runs=0)
        total_generations = 0

        for run in range(config.restarts + 1):
            popsize = config.popsize if config.popsize is not None else int(4 + 3 * math.log(space.dim))
            popsize *= 2**run  # IPOP
            start = list(x0) if run == 0 else [rng.uniform(0.1, 0.9) for _ in range(space.dim)]
            es = cma.CMAEvolutionStrategy(
                start, config.sigma0,
                {"bounds": [0.0, 1.0], "popsize": popsize, "seed": config.seed + run + 1, "verbose": -9},
            )
            result.runs += 1
            run_best, stale, stopped = -math.inf, 0, "max_generations"
            for gen in range(config.generations):
                candidates = es.ask()
                scores = [score_of(space.decode(list(c))) for c in candidates]
                es.tell(candidates, [-s for s in scores])
                total_generations += 1
                gen_best = max(scores)
                gen_best_unit = list(candidates[scores.index(gen_best)])
                if config.opponent_mode == "selfplay":
                    if gen_best > IMPROVEMENT_EPS:  # 相手を上回った個体を次世代の相手（チャンピオン）にする
                        best_score, best_unit = gen_best, gen_best_unit
                        opponent = space.decode(gen_best_unit)
                        result.opponent_updates += 1
                        if out is not None:
                            space.save_params(out / BEST_PARAMS, opponent)
                elif gen_best > best_score + IMPROVEMENT_EPS:
                    best_score, best_unit = gen_best, gen_best_unit
                    if out is not None:
                        space.save_params(out / BEST_PARAMS, space.decode(best_unit))
                if gen_best > run_best + IMPROVEMENT_EPS:
                    run_best, stale = gen_best, 0
                else:
                    stale += 1
                write({
                    "event": "generation", "run": run, "gen": gen, "popsize": popsize,
                    "gen_best": gen_best, "gen_mean": sum(scores) / len(scores), "best_so_far": best_score,
                    "sigma": float(es.sigma), "opponent_updates": result.opponent_updates,
                    "best_params": space.decode(gen_best_unit),
                })
                log(f"[run {run} gen {gen}] best={gen_best:.4f} mean={sum(scores) / len(scores):.4f} "
                    f"best_so_far={best_score:.4f} sigma={es.sigma:.3f}")
                if config.stagnation_gens and stale >= config.stagnation_gens:
                    stopped = "stagnation"
                    break
                if es.stop():
                    stopped = "cma_converged"
                    break
            result.stopped_by.append(stopped)
            log(f"[run {run}] stopped by {stopped}")

        result.best_params = space.decode(best_unit)
        result.best_score = best_score
        result.generations = total_generations
        result.evaluations, result.matches = stats["evaluations"], stats["matches"]
        log(f"[result] baseline={baseline_score:.4f} -> best={best_score:.4f} "
            f"(improvement {result.improvement:+.4f}, {result.evaluations} evaluations, {result.matches} matches)")
        write({"event": "result", "baseline_score": baseline_score, "best_score": best_score,
               "improvement": result.improvement, "evaluations": result.evaluations,
               "matches": result.matches, "stopped_by": result.stopped_by})
        if out is not None:
            space.save_params(out / BEST_PARAMS, result.best_params)
            (out / SUMMARY).write_text(
                json.dumps({
                    "task": space.task, "opponent_mode": config.opponent_mode, "swap_sides": config.swap_sides,
                    "baseline_score": baseline_score, "best_score": best_score, "improvement": result.improvement,
                    "runs": result.runs, "generations": total_generations, "evaluations": result.evaluations,
                    "matches": result.matches, "opponent_updates": result.opponent_updates,
                    "stopped_by": result.stopped_by, "best_params": result.best_params,
                }, indent=2) + "\n",
                encoding="utf-8", newline="\n",
            )
        return result
    finally:
        if jsonl is not None:
            jsonl.close()


def compare_tactics(
    runner: MatchRunner,
    left_params: Mapping[str, float],
    right_params: Mapping[str, float],
    matches: int = 2,
    swap_sides: bool = True,
    weights: FitnessWeights = FitnessWeights(),
    log: Callable[[str], None] = print,
) -> dict:
    """`left_params`（評価対象）対 `right_params` を `matches` 試合行う。`swap_sides` なら奇数試合目は左右を入れ替える。"""
    if matches < 1:
        raise ValueError("matches must be >= 1")
    results: list[MatchMetrics] = []
    per_match = []
    for i in range(matches):
        swapped = swap_sides and i % 2 == 1
        m = _play(runner, left_params, right_params, swapped)
        results.append(m)
        per_match.append({"match": i, "swapped": swapped, "score_for": m.left_score, "score_against": m.right_score,
                          "attack_ratio": m.attack_ratio, "fitness": evaluate_match(m, weights),
                          "elapsed_sim_time": m.elapsed_sim_time, "samples": m.samples})
        log(f"[match {i}{' swapped' if swapped else ''}] {m.left_score}-{m.right_score} "
            f"attack={m.attack_ratio:.2f} fitness={per_match[-1]['fitness']:.3f} "
            f"sim={m.elapsed_sim_time:.2f}s samples={m.samples}")
    summary = aggregate_metrics(results, weights)
    summary["per_match"] = per_match
    return summary
