"""評価関数とエピソード評価器。スコアは「高いほど良い」（CMA-ES へは -score を最小化として渡す）。

評価関数（`score_walk` / `score_kick` / `score_getup`）は `EpisodeTrace`（時刻つきの選手・ボール位置列）だけを入力にする純関数で、
サーバーなしで単体テストできる。エピソードの実行は `EpisodeRunner` プロトコルに分離し、テストではダミーに差し替える。
"""

from __future__ import annotations

import dataclasses
import json
import math
import random
import statistics
import threading
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Mapping, Protocol, Sequence

from .start import FALL_DIRECTIONS, StartNoise, StartPose, default_start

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
    """キックの評価の重み。実サーバーの `--kick-test basic`（type 0）では既定値・#49 プリセットとも毎回蹴った直後に転倒し、
    起き上がりに約 5 s かかった（その間に歩行で 2〜3 m 進める）。そのため転倒は飛距離 3 m 分の損失とみなす。
    蹴って倒れても短く飛ぶだけなら蹴らない（`miss`）より悪くなる。"""

    lateral: float = 1.0  # 左右ズレ（最終 |y| m）のペナルティ係数
    fall: float = 3.0  # 蹴り後（蹴らなかった場合は任意の時点）の転倒ペナルティ
    miss: float = 1.0  # ボールが動かなかったときのペナルティ
    moved_threshold: float = 0.05  # ボールが「蹴られた」とみなす移動量(m)
    settle_sec: float = 0.5  # 蹴られたボールがこの時間ほぼ動かなければ静止したとみなして打ち切る(s)
    settle_m: float = 0.01  # 静止とみなすボールの移動量の上限(m)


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


def make_kick_should_stop(w: KickWeights = KickWeights()) -> StopPredicate:
    """蹴る前に転倒したら打ち切る。蹴った後は転倒しても、ボールが静止する（`settle_sec` の間 `settle_m` 以内）まで観測する
    （転倒で打ち切ると転がっている途中の位置で飛距離を測ってしまう。実測では蹴ってから静止まで約 6 s）。"""

    def stop(samples: Sequence[Sample]) -> bool:
        balls = [x for x in samples if x.ball is not None]
        if not balls:
            return bool(samples) and _fell(samples[-1])
        start, last = balls[0].ball, balls[-1].ball
        assert start is not None and last is not None
        if math.hypot(last[0] - start[0], last[1] - start[1]) <= w.moved_threshold:
            return _fell(samples[-1])  # まだ蹴っていない
        since = balls[-1].t - w.settle_sec
        if balls[0].t > since:
            return False  # 静止を判定できるだけの観測がまだない
        window = [x.ball for x in balls if x.t >= since and x.ball is not None]
        return all(math.hypot(b[0] - last[0], b[1] - last[1]) <= w.settle_m for b in window)

    return stop


kick_should_stop = make_kick_should_stop()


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


# ---- あり得ない観測（外れ値）の検出 ------------------------------------------------------
@dataclass(frozen=True)
class AnomalyLimits:
    """物理的にあり得ない観測とみなす上限。サーバーの不調・配置コマンドの遅延反映などで選手やボールが瞬間移動した
    試行は、候補の良し悪しと無関係に高い（低い）スコアになるため採点しない。"""

    agent_speed: float = 5.0  # 選手（胴体）のサンプル間の水平速度の上限 (m/s)。NAO の歩行は 1 m/s 未満、転倒でも数 m/s
    agent_mean_speed: float = 1.5  # 試行全体の選手の平均水平速度（始点〜終点の直線距離 / 経過時間）の上限 (m/s)
    ball_speed: float = 30.0  # ボールのサンプル間の水平速度の上限 (m/s)。強いキックでも 10 m/s 程度
    jump_m: float = 0.3  # 時刻が進まないサンプル間でこれを超えて動いたら瞬間移動とみなす (m)
    min_mean_sec: float = 1.0  # 平均速度はこの秒数以上観測できたときだけ判定する（短い試行の除算誤差を避ける）

    def __post_init__(self) -> None:
        for name in ("agent_speed", "agent_mean_speed", "ball_speed", "jump_m", "min_mean_sec"):
            value = getattr(self, name)
            if not (math.isfinite(value) and value > 0):
                raise ValueError(f"{name} must be positive")


def _horizontal(a: tuple[float, ...], b: tuple[float, ...]) -> float:
    return math.hypot(b[0] - a[0], b[1] - a[1])


def _jump_reason(name: str, prev_t: float, t: float, dist: float, speed_limit: float, jump_m: float) -> str | None:
    dt = t - prev_t
    if dt <= 1e-9:
        return f"{name} moved {dist:.3f} m without time advancing at t={t:.3f}s" if dist > jump_m else None
    speed = dist / dt
    return f"{name} speed {speed:.1f} m/s exceeds {speed_limit} m/s at t={t:.3f}s" if speed > speed_limit else None


def detect_anomaly(trace: EpisodeTrace, limits: AnomalyLimits = AnomalyLimits()) -> str | None:
    """物理的にあり得ない観測なら理由を、そうでなければ None を返す（サンプル間の瞬間速度と試行全体の平均速度で判定）。"""
    s = trace.samples
    frozen_m = 0.0  # 時刻が進まないまま積算した選手の水平移動量（1 ステップごとは jump_m 以下でも、積算で検出する）
    for prev, cur in zip(s, s[1:]):
        if cur.t - prev.t <= 1e-9:
            frozen_m += _horizontal(prev.agent, cur.agent)
            if frozen_m > limits.jump_m:
                return f"agent moved {frozen_m:.3f} m without time advancing (server clock stalled?) at t={cur.t:.3f}s"
        reason = _jump_reason("agent", prev.t, cur.t, _horizontal(prev.agent, cur.agent), limits.agent_speed, limits.jump_m)
        if reason is None and prev.ball is not None and cur.ball is not None:
            reason = _jump_reason("ball", prev.t, cur.t, _horizontal(prev.ball, cur.ball), limits.ball_speed, limits.jump_m)
        if reason is not None:
            return reason
    if len(s) >= 2 and s[-1].t <= s[0].t:
        return f"sim time did not advance over {len(s)} samples (t={s[0].t:.3f}s -> {s[-1].t:.3f}s; server clock stalled?)"
    if len(s) >= 2 and s[-1].t - s[0].t >= limits.min_mean_sec:
        mean_speed = _horizontal(s[0].agent, s[-1].agent) / (s[-1].t - s[0].t)
        if mean_speed > limits.agent_mean_speed:
            return f"agent mean speed {mean_speed:.2f} m/s exceeds {limits.agent_mean_speed} m/s"
    return None


ANOMALY_SCORE = -1e6  # 全試行が外れ値だった候補のスコア（スコアが非有限の場合と同じく最下位にする）
_anomaly_lock = threading.Lock()
_anomaly_counter = 0


def save_anomaly_trace(
    directory: Path,
    task: str,
    reason: str,
    params: Mapping[str, float],
    start: StartPose | None,
    trace: EpisodeTrace,
) -> Path:
    """外れ値と判定した試行の観測列を JSON で保存する（原因調査用）。並列評価でもファイル名が衝突しない。"""
    global _anomaly_counter
    with _anomaly_lock:
        _anomaly_counter += 1
        index = _anomaly_counter
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"{task}_{time.strftime('%Y%m%d-%H%M%S')}_{index:04d}.json"
    record = {
        "task": task,
        "reason": reason,
        "params": dict(params),
        "start": dataclasses.asdict(start) if start is not None else None,
        "episode_sec": trace.episode_sec,
        "samples": [dataclasses.asdict(x) for x in trace.samples],
    }
    path.write_text(json.dumps(record, indent=1) + "\n", encoding="utf-8", newline="\n")
    return path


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
    `fall_directions` があれば（起き上がり）試行ごとに転倒方向を交互に切り替える。開始方向は `seed` の偶奇で決まるので、
    同じ世代の候補は同じ方向列で評価される。両方向を同数ずつ評価するには `episodes` を偶数にする。
    `anomaly_limits` を超える物理的にあり得ない観測の試行は採点せず、`anomaly_retries` 回までやり直す。
    やり直しても外れ値なら、その試行を平均から除外する（全試行が外れ値なら `ANOMALY_SCORE`）。
    `anomaly_dir` があれば外れ値の観測列を JSON で保存する。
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
        fall_directions: Sequence[str] = (),
        anomaly_limits: AnomalyLimits | None = AnomalyLimits(),
        anomaly_retries: int = 2,
        anomaly_dir: Path | None = None,
        log: Callable[[str], None] = print,
    ) -> None:
        if episode_sec <= 0:
            raise ValueError("episode_sec must be positive")
        if episodes < 1:
            raise ValueError("episodes must be >= 1")
        if anomaly_retries < 0:
            raise ValueError("anomaly_retries must be >= 0")
        unknown = set(fall_directions) - set(FALL_DIRECTIONS)
        if unknown:
            raise ValueError(f"unknown fall directions: {sorted(unknown)}")
        self.task = task
        self.episodes = episodes
        self.start_noise = start_noise if start_noise is not None and start_noise.active else None
        self.fall_directions = tuple(fall_directions)
        self.anomaly_limits = anomaly_limits
        self.anomaly_retries = anomaly_retries
        self.anomaly_dir = anomaly_dir
        self._runner = runner
        self._episode_sec = episode_sec
        self._score_fn = score_fn
        self._stop = stop
        self._log = log

    def _run_once(self, params: Mapping[str, float], start: StartPose | None) -> tuple[Evaluation | None, int]:
        """1 試行を実行して採点する。外れ値ならやり直し、(評価, 外れ値の回数) を返す（やり直しても外れ値なら評価は None）。"""
        anomalies = 0
        for _ in range(self.anomaly_retries + 1):
            trace = self._runner.run(self.task, params, self._stop, self._episode_sec, start=start)
            reason = detect_anomaly(trace, self.anomaly_limits) if self.anomaly_limits is not None else None
            if reason is None:
                result = self._score_fn(trace)
                if not math.isfinite(result.score):
                    return Evaluation(-1e6, {**result.metrics, "non_finite_score": True}), anomalies
                return result, anomalies
            anomalies += 1
            saved = ""
            if self.anomaly_dir is not None:
                saved = f" (trace: {save_anomaly_trace(self.anomaly_dir, self.task, reason, params, start, trace)})"
            self._log(f"[anomaly] {self.task}: {reason}; retrying ({anomalies}/{self.anomaly_retries + 1}){saved}")
        return None, anomalies

    def _start(self, rng: random.Random, index: int, offset: int) -> StartPose | None:
        start = self.start_noise.sample(self.task, rng) if self.start_noise is not None else None
        if not self.fall_directions:
            return start
        direction = self.fall_directions[(index + offset) % len(self.fall_directions)]
        return dataclasses.replace(start or default_start(self.task), fall=direction)

    def evaluate(self, params: Mapping[str, float], seed: int | None = None) -> Evaluation:
        rng = random.Random(seed)
        offset = (seed or 0) % max(len(self.fall_directions), 1)
        results: list[Evaluation] = []
        anomalies = 0
        for i in range(self.episodes):
            result, count = self._run_once(params, self._start(rng, i, offset))
            anomalies += count
            if result is not None:
                results.append(result)
        if not results:
            return Evaluation(ANOMALY_SCORE, {"anomaly": True, "anomalies": anomalies})
        if len(results) == 1 and self.episodes == 1 and self.start_noise is None and not self.fall_directions:
            return results[0] if not anomalies else Evaluation(results[0].score, {**results[0].metrics, "anomalies": anomalies})
        merged = average_evaluations(results)
        if anomalies:
            merged.metrics["anomalies"] = anomalies
        return merged


def create_evaluator(
    task: str,
    runner: EpisodeRunner,
    episode_sec: float,
    walk: WalkWeights | None = None,
    kick: KickWeights | None = None,
    getup: GetUpWeights | None = None,
    episodes: int = 1,
    start_noise: StartNoise | None = None,
    anomaly_dir: Path | None = None,
    anomaly_limits: AnomalyLimits | None = AnomalyLimits(),
) -> EpisodeEvaluator:
    """タスク別の評価器を作る。起き上がりは試行ごとに転倒方向（front / back）を交互に切り替える。"""
    extra = {"episodes": episodes, "start_noise": start_noise, "anomaly_dir": anomaly_dir, "anomaly_limits": anomaly_limits}
    if task == "walk":
        w = walk or WalkWeights()
        return EpisodeEvaluator(task, runner, episode_sec, lambda t: score_walk(t, w), walk_should_stop, **extra)
    if task == "kick":
        k = kick or KickWeights()
        return EpisodeEvaluator(task, runner, episode_sec, lambda t: score_kick(t, k), make_kick_should_stop(k), **extra)
    if task == "getup":
        g = getup or GetUpWeights()
        return EpisodeEvaluator(
            task, runner, episode_sec, lambda t: score_getup(t, g), make_getup_should_stop(g.hold_sec),
            fall_directions=FALL_DIRECTIONS, **extra
        )
    raise ValueError(f"unknown task '{task}' (expected one of: {', '.join(TASKS)})")
