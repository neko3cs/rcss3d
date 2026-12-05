"""評価関数とエピソード評価器。スコアは「高いほど良い」（CMA-ES へは -score を最小化として渡す）。

評価関数（`score_walk` / `score_kick` / `score_getup`）は `EpisodeTrace`（時刻つきの選手・ボール位置列）だけを入力にする純関数で、
サーバーなしで単体テストできる。エピソードの実行は `EpisodeRunner` プロトコルに分離し、テストではダミーに差し替える。
"""

from __future__ import annotations

import math
import random
import statistics
from dataclasses import dataclass, field
from typing import Callable, Mapping, Protocol, Sequence

from .start import StartNoise, StartPose

TASKS = ("walk", "kick", "getup")

FALL_Z = 0.20  # 胴体の高さ(m)がこれ未満なら転倒（直立時は約 0.35〜0.4）
UP_Z = 0.28  # 胴体の高さ(m)がこれ以上なら直立に復帰


@dataclass(frozen=True)
class Sample:
    t: float  # エピソード開始からのシミュレーション時間(s)
    agent: tuple[float, float, float]  # 胴体位置(m)
    yaw_deg: float = 0.0
    ball: tuple[float, float, float] | None = None


@dataclass(frozen=True)
class EpisodeTrace:
    samples: tuple[Sample, ...]
    episode_sec: float


@dataclass(frozen=True)
class Evaluation:
    score: float
    metrics: dict[str, float | bool | None] = field(default_factory=dict)


StopPredicate = Callable[[Sequence[Sample]], bool]


class EpisodeRunner(Protocol):
    def run(
        self,
        task: str,
        params: Mapping[str, float],
        stop: StopPredicate,
        episode_sec: float,
        start: StartPose | None = None,
    ) -> EpisodeTrace:
        """候補パラメータで 1 エピソード実行する。`stop(samples)` が真になったら（転倒など）早期に打ち切る。
        `start` が None ならタスク既定の初期配置を使う。"""
        ...


class Evaluator(Protocol):
    task: str

    def evaluate(self, params: Mapping[str, float], seed: int | None = None) -> Evaluation:
        """`seed` は初期配置のばらつきの乱数シード。同じ seed なら同じ初期配置列で評価する（候補間の比較を公平にする）。"""
        ...


# ---- 共通ヘルパー -----------------------------------------------------------------
def _fell(sample: Sample) -> bool:
    return sample.agent[2] < FALL_Z


def first_fall_time(samples: Sequence[Sample], after: float = -math.inf) -> float | None:
    for s in samples:
        if s.t >= after and _fell(s):
            return s.t
    return None


def _heading_frame(first: Sample) -> tuple[float, float]:
    yaw = math.radians(first.yaw_deg)
    return math.cos(yaw), math.sin(yaw)


def _local_xy(origin: Sample, point: tuple[float, float, float], frame: tuple[float, float]) -> tuple[float, float]:
    """開始姿勢を基準にした（前方, 左）座標。"""
    dx, dy = point[0] - origin.agent[0], point[1] - origin.agent[1]
    cos, sin = frame
    return dx * cos + dy * sin, -dx * sin + dy * cos


# ---- walk -----------------------------------------------------------------------
@dataclass(frozen=True)
class WalkWeights:
    lateral: float = 1.0  # 横ブレ（最大横ずれ m）のペナルティ係数
    fall: float = 5.0  # 転倒の基本ペナルティ。早く倒れるほど最大 2 倍


def score_walk(trace: EpisodeTrace, w: WalkWeights = WalkWeights()) -> Evaluation:
    """前進距離 − 横ブレペナルティ − 転倒ペナルティ（転倒した時点までの距離で評価）。"""
    s = trace.samples
    if not s:
        return Evaluation(-w.fall * 2.0, {"empty": True})
    frame = _heading_frame(s[0])
    t_fall = first_fall_time(s)
    used = [x for x in s if t_fall is None or x.t <= t_fall]
    local = [_local_xy(s[0], x.agent, frame) for x in used]
    forward = local[-1][0]
    lateral = max(abs(y) for _, y in local)
    penalty = 0.0
    if t_fall is not None:
        penalty = w.fall * (1.0 + max(0.0, 1.0 - t_fall / max(trace.episode_sec, 1e-9)))
    return Evaluation(
        forward - w.lateral * lateral - penalty,
        {"forward": forward, "lateral": lateral, "fell": t_fall is not None, "t_fall": t_fall},
    )


def walk_should_stop(samples: Sequence[Sample]) -> bool:
    return bool(samples) and _fell(samples[-1])


# ---- kick -----------------------------------------------------------------------
@dataclass(frozen=True)
class KickWeights:
    lateral: float = 1.0  # 左右ズレ（最終 |y| m）のペナルティ係数
    fall: float = 2.0  # 蹴り後（蹴らなかった場合は任意の時点）の転倒ペナルティ
    miss: float = 1.0  # ボールが動かなかったときのペナルティ
    moved_threshold: float = 0.05  # ボールが「蹴られた」とみなす移動量(m)


def score_kick(trace: EpisodeTrace, w: KickWeights = KickWeights()) -> Evaluation:
    """ボール到達距離（+x 方向）− 左右ズレペナルティ − 蹴り後転倒ペナルティ。"""
    s = [x for x in trace.samples if x.ball is not None]
    if not s:
        return Evaluation(-(w.miss + w.fall), {"empty": True})
    start = s[0].ball
    assert start is not None
    t_kick = next(
        (x.t for x in s if x.ball and math.hypot(x.ball[0] - start[0], x.ball[1] - start[1]) > w.moved_threshold),
        None,
    )
    final = s[-1].ball
    assert final is not None
    distance = final[0] - start[0]
    lateral = abs(final[1] - start[1])
    t_fall = first_fall_time(trace.samples, after=t_kick if t_kick is not None else -math.inf)
    fell = t_fall is not None
    if t_kick is None:
        score = -w.miss
        metrics: dict[str, float | bool | None] = {"distance": 0.0, "lateral": 0.0, "kicked": False, "fell": fell}
    else:
        score = distance - w.lateral * lateral
        metrics = {"distance": distance, "lateral": lateral, "kicked": True, "fell": fell}
    if fell:
        score -= w.fall
    return Evaluation(score, metrics)


def kick_should_stop(samples: Sequence[Sample]) -> bool:
    return bool(samples) and _fell(samples[-1])


# ---- getup ----------------------------------------------------------------------
@dataclass(frozen=True)
class GetUpWeights:
    budget: float = 10.0  # 完了所要時間がこの秒数ならスコア 0（短いほど高得点）
    shift: float = 5.0  # 動作前後の位置ズレ(m)のペナルティ係数
    stability: float = 5.0  # 復帰後の保持窓での胴体高さの揺れ(m)のペナルティ係数
    fail: float = 20.0  # 起き上がれない・復帰後にまた倒れる・そもそも倒れなかった場合のペナルティ
    hold_sec: float = 1.0  # 復帰後に直立・安定を確認する時間(s)


def _recovery(samples: Sequence[Sample]) -> tuple[float | None, float | None]:
    """(最初の転倒時刻, その後最初に直立へ復帰した時刻)。"""
    t_fall = first_fall_time(samples)
    if t_fall is None:
        return None, None
    t_up = next((x.t for x in samples if x.t > t_fall and x.agent[2] >= UP_Z), None)
    return t_fall, t_up


def score_getup(trace: EpisodeTrace, w: GetUpWeights = GetUpWeights()) -> Evaluation:
    """完了所要時間 + 動作後の直立・安定維持 + 動作前後の位置ズレで評価する。

    動作中（転倒〜復帰）の安定性は評価しない（ZMP 等で罰しない）。失敗は一律 `-fail`。
    """
    s = trace.samples
    t_fall, t_up = _recovery(s)
    if t_fall is None:
        return Evaluation(-w.fail, {"fell": False, "recovered": False})
    if t_up is None:
        return Evaluation(-w.fail, {"fell": True, "recovered": False})
    window = [x for x in s if t_up <= x.t <= t_up + w.hold_sec]
    if first_fall_time(window) is not None or any(x.agent[2] < UP_Z for x in window):
        return Evaluation(-w.fail, {"fell": True, "recovered": True, "stable": False})
    # 保持窓を観測し終える前にエピソードが終わった場合は、観測できた範囲で評価する
    before = next((x for x in reversed(s) if x.t < t_fall), s[0])
    shift = math.hypot(window[-1].agent[0] - before.agent[0], window[-1].agent[1] - before.agent[1])
    zs = [x.agent[2] for x in window]
    wobble = max(zs) - min(zs)
    duration = t_up - t_fall
    score = w.budget - duration - w.shift * shift - w.stability * wobble
    return Evaluation(
        score,
        {"fell": True, "recovered": True, "stable": True, "duration": duration, "shift": shift, "wobble": wobble},
    )


def make_getup_should_stop(hold_sec: float = GetUpWeights.hold_sec) -> StopPredicate:
    def stop(samples: Sequence[Sample]) -> bool:
        if not samples:
            return False
        t_fall, t_up = _recovery(samples)
        if t_up is not None:
            if samples[-1].t >= t_up + hold_sec:
                return True
            return samples[-1].agent[2] < FALL_Z  # 復帰後の再転倒は失敗確定
        return False

    return stop


# ---- エピソード評価器 ---------------------------------------------------------------
def average_evaluations(results: Sequence[Evaluation]) -> Evaluation:
    """複数試行の評価を平均する。スコアは平均、数値メトリクスは平均、真偽値メトリクスは真の割合にする。

    試行ごとのスコアと、平均・標準偏差・最小・最大も `episodes` / `scores` / `score_*` としてメトリクスへ残す。
    """
    if not results:
        raise ValueError("results must not be empty")
    scores = [r.score for r in results]
    metrics: dict[str, object] = {}
    for key in dict.fromkeys(k for r in results for k in r.metrics):
        values = [r.metrics[key] for r in results if r.metrics.get(key) is not None]
        if values and all(isinstance(v, bool) for v in values):
            metrics[key] = sum(values) / len(values)
        elif values and all(isinstance(v, (int, float)) and not isinstance(v, bool) for v in values):
            metrics[key] = sum(values) / len(values)
    metrics.update(
        episodes=len(scores),
        scores=scores,
        score_std=statistics.stdev(scores) if len(scores) > 1 else 0.0,
        score_min=min(scores),
        score_max=max(scores),
    )
    return Evaluation(sum(scores) / len(scores), metrics)  # type: ignore[arg-type]


class EpisodeEvaluator:
    """`EpisodeRunner` でエピソードを実行し、タスク別の評価関数でスコアにする。

    `episodes` > 1 なら同じ候補を複数回試行し、平均スコアで評価する（評価ノイズ対策）。
    `start_noise` があれば試行ごとに初期配置をずらす。ずらし方は `evaluate` の `seed` で決まる。
    """

    def __init__(
        self,
        task: str,
        runner: EpisodeRunner,
        episode_sec: float,
        score_fn: Callable[[EpisodeTrace], Evaluation],
        stop: StopPredicate,
        episodes: int = 1,
        start_noise: StartNoise | None = None,
    ) -> None:
        if episode_sec <= 0:
            raise ValueError("episode_sec must be positive")
        if episodes < 1:
            raise ValueError("episodes must be >= 1")
        self.task = task
        self.episodes = episodes
        self.start_noise = start_noise if start_noise is not None and start_noise.active else None
        self._runner = runner
        self._episode_sec = episode_sec
        self._score_fn = score_fn
        self._stop = stop

    def _run_once(self, params: Mapping[str, float], start: StartPose | None) -> Evaluation:
        trace = self._runner.run(self.task, params, self._stop, self._episode_sec, start=start)
        result = self._score_fn(trace)
        if not math.isfinite(result.score):
            return Evaluation(-1e6, {**result.metrics, "non_finite_score": True})
        return result

    def evaluate(self, params: Mapping[str, float], seed: int | None = None) -> Evaluation:
        rng = random.Random(seed)
        results = []
        for _ in range(self.episodes):
            start = self.start_noise.sample(self.task, rng) if self.start_noise is not None else None
            results.append(self._run_once(params, start))
        if len(results) == 1 and self.start_noise is None:
            return results[0]
        return average_evaluations(results)


def create_evaluator(
    task: str,
    runner: EpisodeRunner,
    episode_sec: float,
    walk: WalkWeights | None = None,
    kick: KickWeights | None = None,
    getup: GetUpWeights | None = None,
    episodes: int = 1,
    start_noise: StartNoise | None = None,
) -> EpisodeEvaluator:
    extra = {"episodes": episodes, "start_noise": start_noise}
    if task == "walk":
        w = walk or WalkWeights()
        return EpisodeEvaluator(task, runner, episode_sec, lambda t: score_walk(t, w), walk_should_stop, **extra)
    if task == "kick":
        k = kick or KickWeights()
        return EpisodeEvaluator(task, runner, episode_sec, lambda t: score_kick(t, k), kick_should_stop, **extra)
    if task == "getup":
        g = getup or GetUpWeights()
        return EpisodeEvaluator(
            task, runner, episode_sec, lambda t: score_getup(t, g), make_getup_should_stop(g.hold_sec), **extra
        )
    raise ValueError(f"unknown task '{task}' (expected one of: {', '.join(TASKS)})")
