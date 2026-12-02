import pytest

from tactics.evaluator import (FitnessWeights, MatchMetrics, aggregate_metrics, evaluate_match, invert_metrics,
                               metrics_from_ball_samples)


def m(left=0, right=0, bx=0.0, attack=0.5, dist=15.0, **kw):
    return MatchMetrics(left, right, bx, attack, dist, 45.0, 100, **kw)


def test_score_diff_dominates():
    win_passive = m(left=1, bx=-5.0, attack=0.0, dist=15.0)
    draw_dominant = m(bx=10.0, attack=1.0, dist=0.0)
    assert evaluate_match(win_passive) > evaluate_match(draw_dominant)


def test_territory_breaks_ties_in_scoreless_draw():
    assert evaluate_match(m(bx=4.0, attack=0.7, dist=6.0)) > evaluate_match(m(bx=-4.0, attack=0.3, dist=12.0))


def test_evaluate_formula():
    w = FitnessWeights(score_diff=2.0, ball_x_mean=1.0, attack_ratio=1.0, goal_proximity=3.0)
    # defense=1-0.8=0.2 → attack_edge=0.6、own_goal=15（未計測）→ proximity_edge=(15-7.5)/15=0.5
    x = m(left=2, right=1, bx=3.0, attack=0.8, dist=7.5)
    assert evaluate_match(x, w) == pytest.approx(2 * 1 + 1.0 * 3.0 + 1.0 * 0.6 + 3.0 * 0.5)


def test_even_match_is_zero():
    assert evaluate_match(m(attack=0.5, dist=12.5, defense_ratio=0.5, min_ball_to_own_goal=12.5)) == pytest.approx(0.0)


def test_evaluate_is_zero_sum_under_inversion():
    samples = metrics_from_ball_samples([(5.0, 0.0), (-10.0, 2.0), (-2.0, 1.0), (12.0, -3.0)], 1, 2, 10.0)
    for x in (samples, m(left=1, bx=2.0, attack=0.8, dist=4.0), m(right=2, bx=-3.0, attack=0.2, dist=14.0)):
        assert evaluate_match(invert_metrics(x)) == pytest.approx(-evaluate_match(x))


def test_invert_metrics():
    x = metrics_from_ball_samples([(5.0, 0.0), (-10.0, 0.0), (-2.0, 1.0)], 0, 2, 10.0)
    y = invert_metrics(x)
    assert (y.left_score, y.right_score) == (2, 0)
    assert y.ball_x_mean == pytest.approx(-x.ball_x_mean)
    assert y.attack_ratio == pytest.approx(2 / 3)
    assert y.min_ball_to_opp_goal == pytest.approx(x.min_ball_to_own_goal)
    assert invert_metrics(y).attack_ratio == pytest.approx(x.attack_ratio)


def test_invert_without_symmetric_fields_approximates():
    y = invert_metrics(m(left=1, bx=2.0, attack=0.8))
    assert (y.left_score, y.right_score, y.ball_x_mean) == (0, 1, -2.0)
    assert y.attack_ratio == pytest.approx(0.2)


def test_metrics_from_samples():
    x = metrics_from_ball_samples([(15.0, 0.0), (0.0, 0.0)], 1, 0, 4.0)
    assert x.attack_ratio == 0.5 and x.min_ball_to_opp_goal == 0.0 and x.samples == 2
    assert metrics_from_ball_samples([], 0, 0, 0.0).samples == 0


def test_aggregate():
    r = aggregate_metrics([m(left=2, right=0, attack=0.6), m(left=0, right=1, attack=0.4), m(attack=0.5)])
    assert (r["wins"], r["draws"], r["losses"], r["matches"]) == (1, 1, 1, 3)
    assert r["mean_score_diff"] == pytest.approx(1 / 3)
    assert r["mean_attack_ratio"] == pytest.approx(0.5)
    assert aggregate_metrics([])["matches"] == 0
