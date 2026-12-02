"""試合評価メトリクスと適応度関数。メトリクスは常に「評価対象（左）チーム視点」。相手ゴールは (15, 0)。"""

from __future__ import annotations

import math
from dataclasses import dataclass
from typing import Sequence

OPP_GOAL = (15.0, 0.0)
FIELD_HALF_LENGTH = 15.0


@dataclass(frozen=True)
class MatchMetrics:
    left_score: int
    right_score: int
    ball_x_mean: float  # 左チーム基準（相手ゴールが +15）
    attack_ratio: float  # ボールが x > 0 にあったサンプル割合 [0, 1]
    min_ball_to_opp_goal: float  # ボールと (15, 0) の最小距離 (m)
    elapsed_sim_time: float
    samples: int
    # サイド反転（invert_metrics）に必要な自陣側の対称指標。未計測なら None（反転時は近似する）
    defense_ratio: float | None = None  # ボールが x < 0 にあったサンプル割合
    min_ball_to_own_goal: float | None = None  # ボールと (-15, 0) の最小距離 (m)

    @property
    def score_diff(self) -> int:
        return self.left_score - self.right_score


@dataclass(frozen=True)
class FitnessWeights:
    score_diff: float = 10.0
    ball_x_mean: float = 0.15
    attack_ratio: float = 1.5
    goal_proximity: float = 0.1


def evaluate_match(metrics: MatchMetrics, weights: FitnessWeights = FitnessWeights()) -> float:
    """得点差を主軸に、敵陣支配度で 0-0 でも勾配を与える。互角 = 0、優位 > 0、劣位 < 0 のゼロサム対称
    （`evaluate_match(invert_metrics(m)) == -evaluate_match(m)`）。"""
    defense = metrics.defense_ratio if metrics.defense_ratio is not None else (1.0 - metrics.attack_ratio)
    attack_edge = metrics.attack_ratio - defense  # [-1, 1]、互角で 0
    own_goal = (
        metrics.min_ball_to_own_goal if metrics.min_ball_to_own_goal is not None else FIELD_HALF_LENGTH
    )
    proximity_edge = (own_goal - metrics.min_ball_to_opp_goal) / FIELD_HALF_LENGTH  # 互角で 0
    return (
        weights.score_diff * metrics.score_diff
        + weights.ball_x_mean * metrics.ball_x_mean
        + weights.attack_ratio * attack_edge
        + weights.goal_proximity * proximity_edge
    )


def invert_metrics(metrics: MatchMetrics) -> MatchMetrics:
    """右チーム視点のメトリクスを左（候補）チーム視点へ反転する（`--swap-sides` 用）。"""
    attack = metrics.defense_ratio if metrics.defense_ratio is not None else 1.0 - metrics.attack_ratio
    opp_goal = (
        metrics.min_ball_to_own_goal if metrics.min_ball_to_own_goal is not None else FIELD_HALF_LENGTH
    )
    return MatchMetrics(
        left_score=metrics.right_score,
        right_score=metrics.left_score,
        ball_x_mean=-metrics.ball_x_mean,
        attack_ratio=attack,
        min_ball_to_opp_goal=opp_goal,
        elapsed_sim_time=metrics.elapsed_sim_time,
        samples=metrics.samples,
        defense_ratio=metrics.attack_ratio,
        min_ball_to_own_goal=metrics.min_ball_to_opp_goal,
    )


def metrics_from_ball_samples(
    ball_xy: Sequence[tuple[float, float]], left_score: int, right_score: int, elapsed_sim_time: float
) -> MatchMetrics:
    """ボール位置サンプル列からメトリクスを作る（サンプルなしは中立値）。"""
    n = len(ball_xy)
    if n == 0:
        return MatchMetrics(left_score, right_score, 0.0, 0.5, FIELD_HALF_LENGTH, elapsed_sim_time, 0, 0.5, FIELD_HALF_LENGTH)
    return MatchMetrics(
        left_score=left_score,
        right_score=right_score,
        ball_x_mean=sum(x for x, _ in ball_xy) / n,
        attack_ratio=sum(1 for x, _ in ball_xy if x > 0) / n,
        min_ball_to_opp_goal=min(math.hypot(x - OPP_GOAL[0], y - OPP_GOAL[1]) for x, y in ball_xy),
        elapsed_sim_time=elapsed_sim_time,
        samples=n,
        defense_ratio=sum(1 for x, _ in ball_xy if x < 0) / n,
        min_ball_to_own_goal=min(math.hypot(x + OPP_GOAL[0], y - OPP_GOAL[1]) for x, y in ball_xy),
    )


def aggregate_metrics(
    matches: Sequence[MatchMetrics], weights: FitnessWeights = FitnessWeights()
) -> dict:
    """複数試合（左＝評価対象視点）の勝敗・平均得失点差・平均敵陣滞在率・平均適応度を集計する。"""
    n = len(matches)
    wins = sum(1 for m in matches if m.score_diff > 0)
    losses = sum(1 for m in matches if m.score_diff < 0)
    fitness = [evaluate_match(m, weights) for m in matches]
    mean = lambda xs: sum(xs) / n if n else 0.0  # noqa: E731
    return {
        "matches": n,
        "wins": wins,
        "draws": n - wins - losses,
        "losses": losses,
        "goals_for": sum(m.left_score for m in matches),
        "goals_against": sum(m.right_score for m in matches),
        "mean_score_diff": mean([m.score_diff for m in matches]),
        "mean_attack_ratio": mean([m.attack_ratio for m in matches]),
        "mean_ball_x": mean([m.ball_x_mean for m in matches]),
        "mean_fitness": mean(fitness),
    }
