"""CMA-ES（pycma）最適化ランナー。探索は [0, 1]^dim で行い、評価時に実値へ逆正規化する。

- 世代ごとに JSONL（`generations.jsonl`）へログし、最良パラメータ JSON（`best_params.json`）を改善のたびに保存する。
- 最適化前（既定値）のスコアを先に評価して記録し、最後にベースラインとの比較を出力する。
- 停滞（最良スコアが `stagnation_gens` 世代改善しない）で現在のランを打ち切り、`restarts` が残っていれば
  IPOP（個体数 2 倍・ランダム点から再開）で再スタートする。
"""

from __future__ import annotations

import json
import math
import random
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable

from .evaluators import Evaluator
from .space import SearchSpace

GENERATIONS_LOG = "generations.jsonl"
BEST_PARAMS = "best_params.json"
SUMMARY = "summary.json"
IMPROVEMENT_EPS = 1e-9


@dataclass(frozen=True)
class OptimizerConfig:
    generations: int = 30  # 1 ラン（リスタートごと）あたりの最大世代数
    popsize: int | None = None  # None なら cma 既定 (4 + 3 ln n)
    sigma0: float = 0.3
    restarts: int = 0  # IPOP リスタート回数
    stagnation_gens: int = 0  # 0 なら停滞打ち切りなし
    seed: int = 1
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


@dataclass
class OptimizationResult:
    best_params: dict[str, float]
    best_score: float
    baseline_score: float
    runs: int = 1
    generations: int = 0
    evaluations: int = 0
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


def optimize(
    evaluator: Evaluator,
    space: SearchSpace,
    x0: list[float],
    config: OptimizerConfig = OptimizerConfig(),
    log: Callable[[str], None] = print,
) -> OptimizationResult:
    cma = _import_cma()
    if len(x0) != space.dim:
        raise ValueError(f"x0 must have {space.dim} values")
    out = config.output_dir
    jsonl = None
    if out is not None:
        out.mkdir(parents=True, exist_ok=True)
        jsonl = open(out / GENERATIONS_LOG, "w", encoding="utf-8", newline="\n")

    def write(record: dict) -> None:
        if jsonl is not None:
            jsonl.write(json.dumps(record) + "\n")
            jsonl.flush()

    evaluations = 0

    def score_of(unit: list[float]) -> tuple[float, dict]:
        nonlocal evaluations
        evaluations += 1
        params = space.decode(unit)
        ev = evaluator.evaluate(params)
        return ev.score, ev.metrics

    try:
        baseline_score, base_metrics = score_of(space.encode(space.defaults()))
        log(f"[baseline] score={baseline_score:.4f} metrics={base_metrics}")
        write({"event": "baseline", "score": baseline_score, "metrics": base_metrics, "params": space.defaults()})
        best_score, best_unit = baseline_score, space.encode(space.defaults())
        if out is not None:
            space.save_json(out / BEST_PARAMS, space.decode(best_unit))

        rng = random.Random(config.seed)
        result = OptimizationResult(space.decode(best_unit), best_score, baseline_score, runs=0)
        total_generations = 0

        for run in range(config.restarts + 1):
            popsize = config.popsize if config.popsize is not None else int(4 + 3 * math.log(space.dim))
            popsize *= 2**run  # IPOP
            start = list(x0) if run == 0 else [rng.uniform(0.1, 0.9) for _ in range(space.dim)]
            es = cma.CMAEvolutionStrategy(
                start,
                config.sigma0,
                {"bounds": [0.0, 1.0], "popsize": popsize, "seed": config.seed + run + 1, "verbose": -9},
            )
            result.runs += 1
            run_best = -math.inf
            stale = 0
            stopped = "max_generations"
            for gen in range(config.generations):
                candidates = es.ask()
                scores = []
                for c in candidates:
                    s, _ = score_of(list(c))
                    scores.append(s)
                es.tell(candidates, [-s for s in scores])
                total_generations += 1
                gen_best = max(scores)
                gen_best_unit = list(candidates[scores.index(gen_best)])
                if gen_best > best_score + IMPROVEMENT_EPS:
                    best_score, best_unit = gen_best, gen_best_unit
                    if out is not None:
                        space.save_json(out / BEST_PARAMS, space.decode(best_unit))
                if gen_best > run_best + IMPROVEMENT_EPS:
                    run_best, stale = gen_best, 0
                else:
                    stale += 1
                write(
                    {
                        "event": "generation",
                        "run": run,
                        "gen": gen,
                        "popsize": popsize,
                        "gen_best": gen_best,
                        "gen_mean": sum(scores) / len(scores),
                        "best_so_far": best_score,
                        "sigma": float(es.sigma),
                        "best_params": space.decode(gen_best_unit),
                    }
                )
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
        result.evaluations = evaluations
        log(
            f"[result] baseline={baseline_score:.4f} -> best={best_score:.4f} "
            f"(improvement {result.improvement:+.4f}, {evaluations} evaluations)"
        )
        write({"event": "result", "baseline_score": baseline_score, "best_score": best_score,
               "improvement": result.improvement, "evaluations": evaluations, "stopped_by": result.stopped_by})
        if out is not None:
            space.save_json(out / BEST_PARAMS, result.best_params)
            (out / SUMMARY).write_text(
                json.dumps(
                    {
                        "task": space.task,
                        "baseline_score": baseline_score,
                        "best_score": best_score,
                        "improvement": result.improvement,
                        "runs": result.runs,
                        "generations": total_generations,
                        "evaluations": evaluations,
                        "stopped_by": result.stopped_by,
                        "best_params": result.best_params,
                    },
                    indent=2,
                )
                + "\n",
                encoding="utf-8",
                newline="\n",
            )
        return result
    finally:
        if jsonl is not None:
            jsonl.close()
