"""CMA-ES（pycma）最適化ランナー。探索は [0, 1]^dim で行い、評価時に実値へ逆正規化する。

- 世代ごとに JSONL（`generations.jsonl`）と学習曲線 CSV（`curve.csv`）へログし、最良パラメータ JSON
  （`best_params.json`）を改善のたびに、ランごとの分布の中心（`mean_params_run<r>.json`）を毎世代保存する。
  評価ノイズが大きいと「最良の 1 個体」は運よく高く出た候補になりやすいので、分布の中心も採用候補として残す。
- 最適化前（既定値）のスコアを先に評価して記録し、最後にベースラインとの比較を出力する。
- 同じ世代の候補はすべて同じシード（同じ初期配置列）で評価する（候補間の比較を公平にする）。
- 停滞（`stagnation_metric` の値が `stagnation_gens` 世代改善しない）、σ が `min_sigma` 未満、または pycma の
  停止条件で現在のランを打ち切り、`restarts` が残っていれば IPOP（個体数 2 倍・ランダム点から再開）で再スタートする。
- 評価器を `EvaluatorPool` で渡すと、世代内の候補を複数サーバーで並列に評価する。
- `confirm_evals` > 0 なら、世代最良が最良スコアを上回ったときに確認用の別シード（全候補で共通）でその場で
  `confirm_evals` 回再評価し、その平均が最良スコアを上回ったときだけ最良として更新・保存する（運よく高く出た候補を
  最良にしない）。ベースライン（既定値）も同じシードで同じ回数だけ確認し、その平均を比較の基準にする。
"""

from __future__ import annotations

import json
import math
import random
import statistics
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable

from .evaluators import Evaluator
from .parallel import EvaluatorPool
from .space import SearchSpace

GENERATIONS_LOG = "generations.jsonl"
CURVE_CSV = "curve.csv"
BEST_PARAMS = "best_params.json"
SUMMARY = "summary.json"
IMPROVEMENT_EPS = 1e-9
STAGNATION_METRICS = ("best", "mean")
CURVE_COLUMNS = ("run", "gen", "popsize", "evaluations", "gen_best", "gen_mean", "gen_std", "best_so_far", "sigma")


def mean_params_name(run: int) -> str:
    return f"mean_params_run{run}.json"


@dataclass(frozen=True)
class OptimizerConfig:
    generations: int = 30  # 1 ラン（リスタートごと）あたりの最大世代数
    popsize: int | None = None  # None なら cma 既定 (4 + 3 ln n)
    sigma0: float = 0.3
    restarts: int = 0  # IPOP リスタート回数
    stagnation_gens: int = 0  # 0 なら停滞打ち切りなし
    stagnation_metric: str = "best"  # best: 世代内の最良スコア / mean: 世代平均スコア（単発の高スコアに引きずられない）
    min_sigma: float = 0.0  # σ がこれ未満になったら収束とみなして打ち切る（0 で無効）
    confirm_evals: int = 0  # 新しい最良候補・ベースラインを別シードで再評価する回数（0 で無効 = 世代内の 1 評価で更新）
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
        if self.confirm_evals < 0:
            raise ValueError("confirm_evals must be >= 0")
        if self.stagnation_metric not in STAGNATION_METRICS:
            raise ValueError(f"stagnation_metric must be one of: {', '.join(STAGNATION_METRICS)}")
        if not (self.min_sigma >= 0 and math.isfinite(self.min_sigma)):
            raise ValueError("min_sigma must be >= 0")


@dataclass
class OptimizationResult:
    best_params: dict[str, float]
    best_score: float
    baseline_score: float
    runs: int = 1
    generations: int = 0
    evaluations: int = 0
    stopped_by: list[str] = field(default_factory=list)
    mean_params: list[dict[str, float]] = field(default_factory=list)  # ランごとの最終世代の分布の中心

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


def generation_seed(seed: int, run: int, gen: int) -> int:
    """世代ごとの評価シード（ベースラインは run=-1, gen=0 相当の `seed * 1_000_000`）。"""
    return seed * 1_000_000 + (run + 1) * 10_000 + gen


def confirm_seeds(seed: int, count: int) -> list[int]:
    """最良候補の確認再評価に使うシード。世代のシード（`generation_seed`）と重ならず、全候補・ベースラインで共通にする。"""
    return [seed * 1_000_000 + 900_000 + k for k in range(count)]


def optimize(
    evaluator: Evaluator | EvaluatorPool,
    space: SearchSpace,
    x0: list[float],
    config: OptimizerConfig = OptimizerConfig(),
    log: Callable[[str], None] = print,
) -> OptimizationResult:
    cma = _import_cma()
    if len(x0) != space.dim:
        raise ValueError(f"x0 must have {space.dim} values")
    pool = evaluator if isinstance(evaluator, EvaluatorPool) else EvaluatorPool([evaluator])
    out = config.output_dir
    jsonl = curve = None
    if out is not None:
        out.mkdir(parents=True, exist_ok=True)
        jsonl = open(out / GENERATIONS_LOG, "w", encoding="utf-8", newline="\n")
        curve = open(out / CURVE_CSV, "w", encoding="utf-8", newline="\n")
        curve.write(",".join(CURVE_COLUMNS) + "\n")

    def write(record: dict) -> None:
        if jsonl is not None:
            jsonl.write(json.dumps(record) + "\n")
            jsonl.flush()

    def write_curve(record: dict) -> None:
        if curve is not None:
            curve.write(",".join(repr(record[c]) if isinstance(record[c], float) else str(record[c]) for c in CURVE_COLUMNS) + "\n")
            curve.flush()

    evaluations = 0

    def score_batch(units: list[list[float]], seed: int) -> list[tuple[float, dict]]:
        nonlocal evaluations
        evaluations += len(units)
        results = pool.evaluate_batch([space.decode(u) for u in units], seed)
        return [(ev.score, ev.metrics) for ev in results]

    seeds_for_confirm = confirm_seeds(config.seed, config.confirm_evals)

    def confirm(unit: list[float]) -> list[float]:
        """確認用シードで再評価したスコア列（`confirm_evals` が 0 なら空）。"""
        nonlocal evaluations
        evaluations += len(seeds_for_confirm)
        params = space.decode(unit)
        return [ev.score for ev in pool.evaluate_jobs([(params, seed) for seed in seeds_for_confirm])]

    try:
        [(baseline_score, base_metrics)] = score_batch([space.encode(space.defaults())], config.seed * 1_000_000)
        log(f"[baseline] score={baseline_score:.4f} metrics={base_metrics}")
        record = {"event": "baseline", "score": baseline_score, "metrics": base_metrics, "params": space.defaults(),
                  "episodes_per_eval": pool.episodes, "servers": pool.size, "confirm_evals": config.confirm_evals}
        if seeds_for_confirm:
            # 最良候補は確認再評価の平均で更新するので、比較の基準もベースラインの確認再評価の平均にそろえる
            confirm_scores = confirm(space.encode(space.defaults()))
            record.update(initial_score=baseline_score, confirm_scores=confirm_scores)
            baseline_score = record["score"] = sum(confirm_scores) / len(confirm_scores)
            log(f"[baseline] confirmed score={baseline_score:.4f} over {len(confirm_scores)} evaluations")
        write(record)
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
            mean_params = space.decode(list(es.mean))
            for gen in range(config.generations):
                candidates = es.ask()
                scored = score_batch([list(c) for c in candidates], generation_seed(config.seed, run, gen))
                scores = [s for s, _ in scored]
                es.tell(candidates, [-s for s in scores])
                total_generations += 1
                gen_best = max(scores)
                gen_mean = sum(scores) / len(scores)
                gen_best_unit = list(candidates[scores.index(gen_best)])
                mean_params = space.decode(list(es.mean))
                if gen_best > best_score + IMPROVEMENT_EPS:
                    candidate_score = gen_best
                    if seeds_for_confirm:
                        confirm_scores = confirm(gen_best_unit)
                        candidate_score = sum(confirm_scores) / len(confirm_scores)
                        accepted = candidate_score > best_score + IMPROVEMENT_EPS
                        write({"event": "confirm", "run": run, "gen": gen, "gen_best": gen_best,
                               "confirm_scores": confirm_scores, "confirm_mean": candidate_score,
                               "best_before": best_score, "accepted": accepted, "params": space.decode(gen_best_unit)})
                        log(f"[run {run} gen {gen}] confirm {gen_best:.4f} -> {candidate_score:.4f} "
                            f"({'accepted' if accepted else 'rejected'}, best={best_score:.4f})")
                    if candidate_score > best_score + IMPROVEMENT_EPS:
                        best_score, best_unit = candidate_score, gen_best_unit
                        if out is not None:
                            space.save_json(out / BEST_PARAMS, space.decode(best_unit))
                if out is not None:
                    space.save_json(out / mean_params_name(run), mean_params)
                tracked = gen_best if config.stagnation_metric == "best" else gen_mean
                if tracked > run_best + IMPROVEMENT_EPS:
                    run_best, stale = tracked, 0
                else:
                    stale += 1
                record = {
                    "event": "generation",
                    "run": run,
                    "gen": gen,
                    "popsize": popsize,
                    "evaluations": evaluations,
                    "gen_best": gen_best,
                    "gen_mean": gen_mean,
                    "gen_std": statistics.stdev(scores) if len(scores) > 1 else 0.0,
                    "gen_worst": min(scores),
                    "best_so_far": best_score,
                    "sigma": float(es.sigma),
                    "stale": stale,
                    "best_params": space.decode(gen_best_unit),
                    "mean_params": mean_params,
                }
                write(record)
                write_curve(record)
                log(f"[run {run} gen {gen}] best={gen_best:.4f} mean={gen_mean:.4f} "
                    f"best_so_far={best_score:.4f} sigma={es.sigma:.3f} stale={stale}")
                if config.stagnation_gens and stale >= config.stagnation_gens:
                    stopped = "stagnation"
                    break
                if config.min_sigma and es.sigma < config.min_sigma:
                    stopped = "sigma_converged"
                    break
                if es.stop():
                    stopped = "cma_converged"
                    break
            result.stopped_by.append(stopped)
            result.mean_params.append(mean_params)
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
                        "episodes_per_eval": pool.episodes,
                        "confirm_evals": config.confirm_evals,
                        "servers": pool.size,
                        "stopped_by": result.stopped_by,
                        "best_params": result.best_params,
                        "mean_params": result.mean_params,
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
        if curve is not None:
            curve.close()
