import pytest

from benchmark.metrics import MatchResult, MatchTelemetryCollector, summarize_matches
from monitor.tracker import AgentState


def test_telemetry_collector_counts_attack_falls_and_repositions():
    c = MatchTelemetryCollector()
    # BeforeKickOff 中のサンプルや beam ジャンプは除外される
    c.observe(
        sim_time=0.0,
        play_mode="BeforeKickOff",
        ball_pos=(5.0, 0.0, 0.042),
        agents=[AgentState("Left", 10, (-14.0, 5.0, 0.38), 0.0), AgentState("Right", 10, (14.0, -5.0, 0.38), 0.0)],
    )
    c.observe(
        sim_time=0.2,
        play_mode="PlayOn",
        ball_pos=(2.0, 0.0, 0.042),
        # PlayOn 直後 (grace 0.5s 以内) のジャンプは beam 反映として反則移動に数えない
        agents=[AgentState("Left", 10, (-0.5, 0.0, 0.38), 0.0), AgentState("Right", 10, (0.5, 0.0, 0.38), 0.0)],
    )
    # 転倒: Left が 3 フレーム連続 z <= 0.22 で 1 回カウント
    for i, z in enumerate((0.20, 0.18, 0.15, 0.15), start=1):
        c.observe(
            sim_time=0.2 + i * 0.2,
            play_mode="PlayOn",
            ball_pos=(4.0, 0.0, 0.042),
            agents=[AgentState("Left", 10, (-0.5, 0.0, z), 0.0), AgentState("Right", 10, (0.5, 0.0, 0.38), 0.0)],
        )
    # 起き上がり後にもう一度転倒 + Right に反則強制移動 (2.5m ジャンプ)
    c.observe(
        sim_time=1.2,
        play_mode="PlayOn",
        ball_pos=(-2.0, 0.0, 0.042),
        agents=[AgentState("Left", 10, (-0.5, 0.0, 0.36), 0.0), AgentState("Right", 10, (3.0, 0.0, 0.38), 0.0)],
    )
    for i in range(3):
        c.observe(
            sim_time=1.4 + i * 0.2,
            play_mode="PlayOn",
            ball_pos=(-2.0, 0.0, 0.042),
            agents=[AgentState("Left", 10, (-0.5, 0.0, 0.16), 0.0), AgentState("Right", 10, (3.0, 0.0, 0.38), 0.0)],
        )

    res = c.build_result(match_index=0, left_score=2, right_score=1, elapsed_sim_time=10.0)
    assert res.team_a_score == 2 and res.team_b_score == 1 and res.outcome == "win"
    assert res.ball_samples == 9
    assert res.team_a_attack_ratio == pytest.approx(5 / 9)
    assert res.team_b_attack_ratio == pytest.approx(4 / 9)
    assert res.team_a_falls == 2 and res.team_b_falls == 0
    assert res.team_a_repositions == 0 and res.team_b_repositions == 1


def test_on_play_reset_ignores_beam_jump_across_reset():
    c = MatchTelemetryCollector()
    for i in range(5):
        c.observe(
            sim_time=i * 0.2,
            play_mode="PlayOn",
            ball_pos=(0.0, 0.0, 0.042),
            agents=[AgentState("Left", 10, (-0.5, 0.0, 0.38), 0.0), AgentState("Right", 10, (0.5, 0.0, 0.38), 0.0)],
        )
    # 猶予時間超過後の PlayOn 継続中にリセット -> 再 beam 相当の大移動はカウントしない
    c.on_play_reset()
    for i in range(5):
        c.observe(
            sim_time=10.0 + i * 0.2,
            play_mode="PlayOn",
            ball_pos=(0.0, 0.0, 0.042),
            agents=[AgentState("Left", 10, (-10.0, 3.0, 0.38), 0.0), AgentState("Right", 10, (10.0, -3.0, 0.38), 0.0)],
        )

    res = c.build_result(match_index=0, left_score=0, right_score=0, elapsed_sim_time=11.0)
    assert res.team_a_repositions == 0 and res.team_b_repositions == 0


def test_match_result_flip_and_summarize():
    m0 = MatchResult(0, False, 3, 1, 0.7, 0.3, 4.0, 1, 3, 0, 2, 60.0, 100)
    m1_raw = MatchResult(1, False, 0, 2, 0.2, 0.8, -5.0, 4, 1, 1, 0, 60.0, 100)
    m1 = m1_raw.flipped(match_index=1, swapped=True)
    assert m1.team_a_score == 2 and m1.team_b_score == 0 and m1.swapped is True
    assert m1.ball_x_mean == pytest.approx(5.0)
    assert m1.team_a_falls == 1 and m1.team_b_falls == 4
    assert m1.team_a_repositions == 0 and m1.team_b_repositions == 1

    s = summarize_matches([m0, m1])
    assert s.matches == 2 and s.wins == 2 and s.draws == 0 and s.losses == 0
    assert s.win_rate == pytest.approx(1.0)
    assert s.goals_for == 5 and s.goals_against == 1
    assert s.mean_score_diff == pytest.approx(2.0)
    assert s.mean_team_a_attack_ratio == pytest.approx(0.75)
    assert s.mean_team_a_falls == pytest.approx(1.0)
    assert s.mean_team_b_repositions == pytest.approx(1.5)
