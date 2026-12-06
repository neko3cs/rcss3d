import math

import pytest

from cmaes.evaluators import (
    EpisodeTrace,
    GetUpWeights,
    KickWeights,
    Sample,
    WalkWeights,
    create_evaluator,
    make_kick_should_stop,
    make_getup_should_stop,
    score_getup,
    score_kick,
    score_walk,
    walk_should_stop,
)

STAND = 0.38
LYING = 0.10


def trace(samples, episode_sec=10.0):
    return EpisodeTrace(tuple(samples), episode_sec)


def walk_samples(speed=0.5, drift=0.0, fall_at=None, until=10.0, dt=0.5):
    out, t = [], 0.0
    while t <= until + 1e-9:
        z = LYING if fall_at is not None and t >= fall_at else STAND
        out.append(Sample(t, (speed * t, drift * t, z)))
        t += dt
    return out


# ---- walk -----------------------------------------------------------------------
def test_walk_rewards_forward_distance():
    slow = score_walk(trace(walk_samples(speed=0.2)))
    fast = score_walk(trace(walk_samples(speed=0.5)))
    assert fast.score > slow.score
    assert fast.metrics["forward"] == pytest.approx(5.0)
    assert fast.metrics["fell"] is False


def test_walk_penalizes_lateral_drift():
    straight = score_walk(trace(walk_samples(drift=0.0)))
    drifting = score_walk(trace(walk_samples(drift=0.1)))
    assert straight.score - drifting.score == pytest.approx(WalkWeights().lateral * 1.0)
    assert drifting.metrics["lateral"] == pytest.approx(1.0)


def test_walk_measures_in_start_heading_frame():
    samples = [Sample(t, (-t * 0.5, 0.0, STAND), 180.0) for t in (0.0, 5.0, 10.0)]
    r = score_walk(trace(samples))
    assert r.metrics["forward"] == pytest.approx(5.0)
    assert r.metrics["lateral"] == pytest.approx(0.0, abs=1e-9)


def test_walk_fall_is_penalized_and_earlier_is_worse():
    ok = score_walk(trace(walk_samples()))
    late = score_walk(trace(walk_samples(fall_at=8.0)))
    early = score_walk(trace(walk_samples(fall_at=2.0)))
    assert ok.score > late.score > early.score
    assert early.metrics["fell"] is True and early.metrics["t_fall"] == 2.0
    # 転倒後の位置（倒れた後に進んだ距離）は距離に含めない
    assert early.metrics["forward"] == pytest.approx(1.0)


def test_walk_early_stop_predicate_and_empty_trace():
    assert walk_should_stop([Sample(0.0, (0, 0, STAND))]) is False
    assert walk_should_stop([Sample(0.0, (0, 0, LYING))]) is True
    assert walk_should_stop([]) is False
    assert score_walk(trace([])).score < 0


# ---- kick -----------------------------------------------------------------------
def kick_samples(ball_end=(3.0, 0.0), kick_at=1.0, fall_at=None, until=6.0):
    out, t = [], 0.0
    while t <= until + 1e-9:
        bx = 0.0 if t < kick_at else ball_end[0]
        by = 0.0 if t < kick_at else ball_end[1]
        z = LYING if fall_at is not None and t >= fall_at else STAND
        out.append(Sample(t, (-0.5, 0.0, z), 0.0, (bx, by, 0.04)))
        t += 0.5
    return out


def test_kick_rewards_distance_and_penalizes_lateral_error():
    straight = score_kick(trace(kick_samples((3.0, 0.0))))
    crooked = score_kick(trace(kick_samples((3.0, 1.0))))
    far = score_kick(trace(kick_samples((5.0, 0.0))))
    assert far.score > straight.score > crooked.score
    assert straight.score == pytest.approx(3.0)
    assert crooked.score == pytest.approx(3.0 - KickWeights().lateral * 1.0)


def test_kick_fall_after_kick_is_penalized_but_fall_before_is_too_when_ball_never_moves():
    clean = score_kick(trace(kick_samples()))
    fell_after = score_kick(trace(kick_samples(fall_at=3.0)))
    assert clean.score - fell_after.score == pytest.approx(KickWeights().fall)
    assert fell_after.metrics["fell"] is True


def test_kick_fall_before_the_kick_is_not_blamed_on_the_kick_phase():
    # 蹴る前に転倒 → 蹴り後の転倒ペナルティ対象外（ボールは蹴られたので距離は評価）
    r = score_kick(trace(kick_samples(kick_at=4.0, fall_at=1.0)))
    assert r.metrics["fell"] is True  # 蹴り後も倒れたまま


def test_kick_stop_waits_for_the_ball_to_settle_even_after_a_fall():
    stop = make_kick_should_stop()

    def ball_at(t, x, z=0.38):
        return Sample(t, (-0.17, 0.08, z), 0.0, (x, 0.0, 0.042))

    assert not stop([])
    assert stop([ball_at(0.0, 0.0), ball_at(0.5, 0.0, z=0.1)])  # 蹴る前の転倒は打ち切る
    assert not stop([ball_at(0.0, 0.0), ball_at(0.5, 0.0)])
    rolling = [ball_at(0.0, 0.0), ball_at(2.0, 0.5, z=0.1), ball_at(2.3, 1.0, z=0.1), ball_at(2.6, 1.4, z=0.1)]
    assert not stop(rolling)  # 蹴った後の転倒では打ち切らず、転がっている間は観測を続ける
    settled = [*rolling, ball_at(2.8, 1.6, z=0.1), ball_at(3.0, 1.605, z=0.1), ball_at(3.3, 1.605, z=0.1)]
    assert stop(settled)
    assert not stop([ball_at(0.0, 0.0), ball_at(0.1, 0.5), ball_at(0.3, 0.5)])  # 静止の判定には settle_sec 分の観測が要る


def test_kick_miss():
    r = score_kick(trace(kick_samples(ball_end=(0.0, 0.0))))
    assert r.metrics["kicked"] is False
    assert r.score == pytest.approx(-KickWeights().miss)
    assert score_kick(trace([])).score < 0


def test_kick_never_beats_a_real_kick_when_missing():
    assert score_kick(trace(kick_samples(ball_end=(0.0, 0.0)))).score < score_kick(trace(kick_samples((0.5, 0.0)))).score


# ---- getup ----------------------------------------------------------------------
def getup_samples(fall_at=1.0, up_at=4.0, until=8.0, shift=0.0, wobble=0.0, refall_at=None, never_fall=False):
    out, t = [], 0.0
    while t <= until + 1e-9:
        if never_fall:
            z = STAND
        elif t < fall_at:
            z = STAND
        elif t < up_at:
            z = LYING
        else:
            z = STAND + (wobble if int(t * 2) % 2 else 0.0)
        if refall_at is not None and t >= refall_at:
            z = LYING
        x = 0.0 if t < up_at else shift
        out.append(Sample(t, (x, 0.0, z)))
        t += 0.5
    return out


def test_getup_faster_is_better():
    fast = score_getup(trace(getup_samples(up_at=3.0)))
    slow = score_getup(trace(getup_samples(up_at=6.0)))
    assert fast.score > slow.score
    assert fast.metrics["duration"] == pytest.approx(2.0)


def test_getup_penalizes_position_shift_and_post_motion_wobble():
    base = score_getup(trace(getup_samples()))
    shifted = score_getup(trace(getup_samples(shift=0.4)))
    wobbly = score_getup(trace(getup_samples(wobble=0.05)))
    assert base.score - shifted.score == pytest.approx(GetUpWeights().shift * 0.4)
    assert base.score > wobbly.score
    assert wobbly.metrics["stable"] is True


def test_getup_does_not_penalize_in_motion_instability():
    # 動作中（転倒〜復帰）の高さの揺れは罰しない: 途中で z が複数値をとっても所要時間のみで決まる
    samples = getup_samples()
    for i, s in enumerate(samples):
        if 1.0 < s.t < 4.0:
            samples[i] = Sample(s.t, (0.0, 0.0, LYING + 0.05 * (i % 3)))
    assert score_getup(trace(samples)).score == pytest.approx(score_getup(trace(getup_samples())).score)


def test_getup_failures_get_large_penalty():
    fail = GetUpWeights().fail
    never_up = score_getup(trace(getup_samples(up_at=99.0)))
    refall = score_getup(trace(getup_samples(up_at=3.0, refall_at=3.5)))
    no_fall = score_getup(trace(getup_samples(never_fall=True)))
    for r in (never_up, refall, no_fall):
        assert r.score == pytest.approx(-fail)
    assert never_up.score < score_getup(trace(getup_samples(up_at=8.0, until=9.5))).score


def test_getup_stop_predicate_stops_after_hold_or_refall():
    stop = make_getup_should_stop(hold_sec=1.0)
    s = getup_samples(up_at=3.0, until=8.0)
    assert stop(s[:6]) is False  # 復帰前
    assert stop([x for x in s if x.t <= 4.0]) is True  # 復帰後 1 秒保持
    assert stop([x for x in s if x.t <= 3.5]) is False
    assert stop(getup_samples(up_at=3.0, refall_at=3.5, until=3.5)) is True
    assert stop([]) is False


# ---- evaluator ------------------------------------------------------------------
class FakeRunner:
    def __init__(self, samples):
        self.samples, self.calls = samples, []

    def run(self, task, params, stop, episode_sec, start=None):
        self.calls.append((task, dict(params), episode_sec))
        return EpisodeTrace(tuple(self.samples), episode_sec)


@pytest.mark.parametrize("task,samples", [("walk", walk_samples()), ("kick", kick_samples()), ("getup", getup_samples())])
def test_evaluator_uses_runner_and_scores(task, samples):
    runner = FakeRunner(samples)
    ev = create_evaluator(task, runner, 12.0)
    result = ev.evaluate({"gain": 0.5})
    assert runner.calls == [(task, {"gain": 0.5}, 12.0)]
    assert math.isfinite(result.score)


def test_evaluator_guards_non_finite_scores_and_bad_args():
    bad = FakeRunner([Sample(0.0, (math.nan, 0.0, STAND)), Sample(1.0, (math.nan, 0.0, STAND))])
    assert create_evaluator("walk", bad, 5.0).evaluate({}).score == -1e6
    with pytest.raises(ValueError):
        create_evaluator("walk", bad, 0.0)
    with pytest.raises(ValueError):
        create_evaluator("jump", bad, 5.0)
