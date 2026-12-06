"""候補パラメータを固定して再評価し、平均・ばらつきで比較する CLI（プリセット採否の判断用）。

    uv run --project src/tools --group cmaes python src/tools/cmaes/reeval_cmaes.py --task walk \\
        --candidate default --candidate preset=presets/cmaes/walk_type0.json \\
        --candidate new=runs/cmaes/walk/mean_params_run0.json --episodes 10 --servers 4

全候補を同じシード列（同じ初期配置列）で評価するので、基準（最初の `--candidate`）との差は試行ごとの対応のある差で
比べる。差の平均が標準誤差の 2 倍を超えれば、誤差では説明しにくい差とみなせる。
"""

from __future__ import annotations

import argparse
import json
import math
import statistics
import sys
from pathlib import Path
from typing import Mapping, Sequence

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from cmaes.cli_common import (  # noqa: E402
    ANOMALY_DIR,
    add_episode_args,
    add_server_args,
    episode_sec,
    open_pool,
    validate_args,
)
from cmaes.evaluators import TASKS, Evaluation  # noqa: E402
from cmaes.parallel import EvaluatorPool  # noqa: E402
from cmaes.space import SearchSpace, get_space  # noqa: E402

DEFAULT_LABEL = "default"
# `average_evaluations` が付ける集計用のキー（試行ごとのメトリクスではないので平均しない）
_AGGREGATE_KEYS = frozenset({"episodes", "scores", "score_std", "score_min", "score_max"})


def parse_candidate(text: str) -> tuple[str, Path | None]:
    """`default` / `LABEL=PATH` / `PATH`（ラベルはファイル名）を (ラベル, パス) にする。パス None は既定値。"""
    if text == DEFAULT_LABEL:
        return DEFAULT_LABEL, None
    label, sep, path = text.partition("=")
    if not sep:
        return Path(text).stem, Path(text)
    if not label or not path:
        raise ValueError(f"invalid --candidate '{text}' (expected default, LABEL=PATH or PATH)")
    return label, Path(path)


def load_candidates(space: SearchSpace, specs: Sequence[str]) -> list[tuple[str, dict[str, float]]]:
    candidates = []
    for spec in specs:
        label, path = parse_candidate(spec)
        params = space.defaults() if path is None else {**space.defaults(), **space.load_json(path)}
        candidates.append((label, params))
    labels = [label for label, _ in candidates]
    if len(set(labels)) != len(labels):
        raise ValueError(f"candidate labels must be unique (got {labels})")
    return candidates


def _stats(values: Sequence[float]) -> dict[str, float]:
    n = len(values)
    std = statistics.stdev(values) if n > 1 else 0.0
    return {"mean": sum(values) / n, "std": std, "sem": std / math.sqrt(n), "min": min(values), "max": max(values)}


def _metric_means(results: Sequence[Evaluation]) -> dict[str, float]:
    """数値メトリクスは平均、真偽値メトリクスは真の割合。"""
    out: dict[str, float] = {}
    for key in dict.fromkeys(k for r in results for k in r.metrics if k not in _AGGREGATE_KEYS):
        values = [r.metrics[key] for r in results if isinstance(r.metrics.get(key), (int, float))]
        if values:
            out[key] = sum(float(v) for v in values) / len(values)
    return out


def summarize(
    candidates: Sequence[tuple[str, Mapping[str, float]]], results: Mapping[str, Sequence[Evaluation]]
) -> dict:
    """候補ごとの統計と、最初の候補（基準）に対する対応のある差を集計する。"""
    base_label = candidates[0][0]
    base_scores = [r.score for r in results[base_label]]
    summary = {"baseline": base_label, "candidates": []}
    for label, params in candidates:
        scores = [r.score for r in results[label]]
        entry = {"label": label, "episodes": len(scores), "score": _stats(scores), "scores": scores,
                 "metrics": _metric_means(results[label]), "params": dict(params)}
        if label != base_label:
            diff = _stats([s - b for s, b in zip(scores, base_scores)])
            entry["diff_vs_baseline"] = {**diff, "significant": diff["mean"] > 2 * diff["sem"] and len(scores) > 1}
        summary["candidates"].append(entry)
    return summary


def format_table(summary: dict) -> str:
    lines = [f"{'candidate':<16} {'mean':>9} {'std':>8} {'min':>9} {'max':>9} {'diff':>9} {'±2se':>8}"]
    for c in summary["candidates"]:
        s = c["score"]
        d = c.get("diff_vs_baseline")
        tail = f" {d['mean']:>+9.3f} {2 * d['sem']:>8.3f}{' *' if d['significant'] else ''}" if d else f" {'(base)':>9}"
        lines.append(f"{c['label']:<16} {s['mean']:>9.3f} {s['std']:>8.3f} {s['min']:>9.3f} {s['max']:>9.3f}{tail}")
    return "\n".join(lines)


def reevaluate(
    pool: EvaluatorPool, candidates: Sequence[tuple[str, Mapping[str, float]]], episodes: int, seed: int
) -> dict:
    seeds = [seed * 1_000 + i for i in range(episodes)]
    jobs = [(params, s) for _, params in candidates for s in seeds]
    flat = pool.evaluate_jobs(jobs)
    results = {label: flat[i * episodes:(i + 1) * episodes] for i, (label, _) in enumerate(candidates)}
    return summarize(candidates, results)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--task", choices=TASKS, required=True)
    p.add_argument("--candidate", action="append", required=True,
                   help="評価する候補（default / LABEL=PATH / PATH）。繰り返し指定、最初が比較の基準")
    p.add_argument("--episodes", type=int, default=10,
                   help="候補ごとの試行数（getup は試行ごとに転倒方向 front/back を交互に切り替えるので偶数を推奨）")
    p.add_argument("--seed", type=int, default=1, help="初期配置のばらつきのシード（全候補で共通）")
    p.add_argument("--output", type=Path, default=None, help="結果 JSON（既定: runs/cmaes/reeval_<task>.json）")
    add_episode_args(p)
    add_server_args(p)
    return p


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    space = get_space(args.task)
    try:
        validate_args(args)
        if args.episodes < 1:
            raise ValueError("--episodes must be >= 1")
        candidates = load_candidates(space, args.candidate)
    except (ValueError, OSError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    output = args.output or Path("runs") / "cmaes" / f"reeval_{args.task}.json"
    with open_pool(args, args.task, episodes=1, anomaly_dir=output.parent / ANOMALY_DIR) as pool:
        summary = reevaluate(pool, candidates, args.episodes, args.seed)
    summary.update(task=args.task, episode_sec=episode_sec(args, args.task),
                   start_noise={"xy_m": args.start_noise_xy, "yaw_deg": args.start_noise_yaw}, seed=args.seed)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(format_table(summary))
    print(f"results: {output}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
