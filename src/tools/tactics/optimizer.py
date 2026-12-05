"""戦術パラメータの CMA-ES 自己対戦最適化と、2 パラメータの比較検証。

- 適応度は候補（左）対 相手の試合の `evaluate_match`。`swap_sides` なら左右を入れ替えた試合も行い平均する。
- `opponent_mode="fixed"`: 相手はベースライン固定。`"selfplay"`: 世代の最良スコアが正（互角 0 や劣位では更新しない）なら、その個体を次世代の相手（チャンピオン）へ更新する。
  selfplay では相手が変わるためスコアは世代間で比較できず、`best_params` は最後に相手を上回ったチャンピオンになる。
- `repeats` は 1 評価あたりの対戦回数（`swap_sides` なら 1 回 = 左右 2 試合）。試合ごとのノイズが大きいため平均をとる。
- 成果物は `src/tools/cmaes/optimizer.py` と同形式（`generations.jsonl` / `best_params.json` / `summary.json`）。
  加えて世代ごとに `checkpoint.pkl`（CMA-ES の内部状態を含む）を保存し、`resume=True` で中断した次の世代から再開できる。
"""

from __future__ import annotations

import json
import math
import os
import pickle
import random
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Callable, Mapping

from .evaluator import FitnessWeights, MatchMetrics, aggregate_metrics, evaluate_match, invert_metrics
from .match_runner import MatchRunner
from .space import TacticsParameterSpace

GENERATIONS_LOG = "generations.jsonl"
BEST_PARAMS = "best_params.json"
SUMMARY = "summary.json"
CHECKPOINT = "checkpoint.pkl"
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
    repeats: int = 1
    output_dir: Path | None = None
    resume: bool = False
    # 試合条件（人数・試合時間・FatProxy の有無など）。最適化には使わず、再開時の一致確認だけに使う。
    match_settings: Mapping[str, object] = field(default_factory=dict)

    def __post_init__(self) -> None:
        if self.generations < 1:
            raise ValueError("generations must be >= 1")
        if self.repeats < 1:
            raise ValueError("repeats must be >= 1")
        if self.resume and self.output_dir is None:
            raise ValueError("resume requires output_dir")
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


def _checkpoint_key(
    config: TacticsOptimizerConfig, baseline: Mapping[str, float], x0: list[float], weights: FitnessWeights,
) -> dict:
    """再開時に一致を確認する設定（途中で変えると CMA-ES の状態やスコアの意味が変わるもの）。"""
    return {"popsize": config.popsize, "sigma0": config.sigma0, "seed": config.seed,
            "opponent_mode": config.opponent_mode, "swap_sides": config.swap_sides, "repeats": config.repeats,
            "match": dict(config.match_settings), "baseline": dict(baseline), "x0": list(x0),
            "weights": asdict(weights)}


def _load_checkpoint(out: Path, key: dict) -> dict:
    path = out / CHECKPOINT
    if not path.exists():
        raise ValueError(f"no checkpoint to resume from: {path}")
    # pycma の CMAEvolutionStrategy は pickle でしか丸ごと保存できない。読み込むのは自分の out_dir に
    # このツールが書いた checkpoint.pkl だけで、他人から受け取ったファイルを渡す用途は想定しない。
    state = pickle.loads(path.read_bytes())
    saved = state["config"]
    differ = sorted(k for k in key.keys() | saved.keys() if saved.get(k) != key.get(k))
    if differ:
        raise ValueError(f"resume settings differ from the checkpoint: {', '.join(differ)}")
    return state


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
    key = _checkpoint_key(config, baseline, x0, weights)
    state = _load_checkpoint(out, key) if config.resume and out is not None else None
    jsonl = None
    if out is not None:
        out.mkdir(parents=True, exist_ok=True)
        log_path = out / GENERATIONS_LOG
        if state is not None and log_path.exists():
            # チェックポイントより後に書かれた行（落ちた世代の記録）は再開後に書き直すので捨てる
            with open(log_path, "rb+") as f:
                f.truncate(state["log_size"])
        jsonl = open(log_path, "a" if state else "w", encoding="utf-8", newline="\n")

    def write(record: dict) -> None:
        if jsonl is not None:
            jsonl.write(json.dumps(record) + "\n")
            jsonl.flush()

    def save_state() -> None:
        if out is None:
            return
        state["log_size"] = (out / GENERATIONS_LOG).stat().st_size  # write() は毎回 flush 済み
        tmp = out / (CHECKPOINT + ".tmp")
        tmp.write_bytes(pickle.dumps(state))
        os.replace(tmp, out / CHECKPOINT)  # 書き込み途中で落ちても前の世代の状態を壊さない

    def score_of(params: Mapping[str, float]) -> float:
        state["evaluations"] += 1
        sides = (False, True) if config.swap_sides else (False,)
        scores = []
        for _ in range(config.repeats):
            for swapped in sides:
                state["matches"] += 1
                scores.append(evaluate_match(_play(runner, params, state["opponent"], swapped), weights))
        return sum(scores) / len(scores)

    try:
        if state is None:
            state = {
                "config": key, "evaluations": 0, "matches": 0, "opponent": dict(baseline),
                "rng": random.Random(config.seed), "run": 0, "gen": 0, "es": None, "run_best": -math.inf,
                "stale": 0, "popsize": 0, "runs": 0, "total_generations": 0, "opponent_updates": 0,
                "stopped_by": [],
            }
            baseline_score = score_of(baseline)
            log(f"[baseline] score={baseline_score:.4f}")
            write({"event": "baseline", "score": baseline_score, "params": baseline})
            state.update(baseline_score=baseline_score, best_score=baseline_score, best_unit=space.encode(baseline))
            if out is not None:
                space.save_params(out / BEST_PARAMS, space.decode(state["best_unit"]))
            save_state()
        else:
            log(f"[resume] run {state['run']} gen {state['gen']} "
                f"({state['evaluations']} evaluations, {state['matches']} matches done)")
            write({"event": "resume", "run": state["run"], "gen": state["gen"]})
            if out is not None:  # 落ちた世代で更新された best_params.json をチェックポイント時点へ戻す
                space.save_params(out / BEST_PARAMS, space.decode(state["best_unit"]))

        baseline_score = state["baseline_score"]
        while state["run"] <= config.restarts:
            run = state["run"]
            if state["es"] is None:
                popsize = config.popsize if config.popsize is not None else int(4 + 3 * math.log(space.dim))
                popsize *= 2**run  # IPOP
                start = list(x0) if run == 0 else [state["rng"].uniform(0.1, 0.9) for _ in range(space.dim)]
                state["es"] = cma.CMAEvolutionStrategy(
                    start, config.sigma0,
                    {"bounds": [0.0, 1.0], "popsize": popsize, "seed": config.seed + run + 1, "verbose": -9},
                )
                state.update(popsize=popsize, gen=0, run_best=-math.inf, stale=0, runs=state["runs"] + 1)
            es, popsize, gen = state["es"], state["popsize"], state["gen"]

            candidates = es.ask()
            scores = [score_of(space.decode(list(c))) for c in candidates]
            es.tell(candidates, [-s for s in scores])
            state["total_generations"] += 1
            gen_best = max(scores)
            gen_best_unit = list(candidates[scores.index(gen_best)])
            if config.opponent_mode == "selfplay":
                if gen_best > IMPROVEMENT_EPS:  # 相手を上回った個体を次世代の相手（チャンピオン）にする
                    state["best_score"], state["best_unit"] = gen_best, gen_best_unit
                    state["opponent"] = space.decode(gen_best_unit)
                    state["opponent_updates"] += 1
                    if out is not None:
                        space.save_params(out / BEST_PARAMS, state["opponent"])
            elif gen_best > state["best_score"] + IMPROVEMENT_EPS:
                state["best_score"], state["best_unit"] = gen_best, gen_best_unit
                if out is not None:
                    space.save_params(out / BEST_PARAMS, space.decode(gen_best_unit))
            if gen_best > state["run_best"] + IMPROVEMENT_EPS:
                state["run_best"], state["stale"] = gen_best, 0
            else:
                state["stale"] += 1
            gen_mean = sum(scores) / len(scores)
            write({
                "event": "generation", "run": run, "gen": gen, "popsize": popsize,
                "gen_best": gen_best, "gen_mean": gen_mean, "best_so_far": state["best_score"],
                "sigma": float(es.sigma), "opponent_updates": state["opponent_updates"],
                "matches": state["matches"], "best_params": space.decode(gen_best_unit),
            })
            log(f"[run {run} gen {gen}] best={gen_best:.4f} mean={gen_mean:.4f} "
                f"best_so_far={state['best_score']:.4f} sigma={es.sigma:.3f}")

            stopped = None
            if config.stagnation_gens and state["stale"] >= config.stagnation_gens:
                stopped = "stagnation"
            elif es.stop():
                stopped = "cma_converged"
            elif gen + 1 >= config.generations:
                stopped = "max_generations"
            if stopped is None:
                state["gen"] = gen + 1
            else:
                state["stopped_by"].append(stopped)
                state.update(run=run + 1, gen=0, es=None)
                log(f"[run {run}] stopped by {stopped}")
            save_state()

        best_score, best_unit = state["best_score"], state["best_unit"]
        result = TacticsOptimizationResult(
            space.decode(best_unit), best_score, baseline_score, runs=state["runs"],
            generations=state["total_generations"], evaluations=state["evaluations"], matches=state["matches"],
            opponent_updates=state["opponent_updates"], stopped_by=list(state["stopped_by"]),
        )
        total_generations = state["total_generations"]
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
                    "repeats": config.repeats, "baseline_score": baseline_score, "best_score": best_score, "improvement": result.improvement,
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
