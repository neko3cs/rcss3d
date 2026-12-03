import math

import pytest

from monitor.tracker import MonitorTracker


def slt(x=0.0, y=0.0, z=0.0, yaw_deg=0.0):
    c, s = math.cos(math.radians(yaw_deg)), math.sin(math.radians(yaw_deg))
    return f"(SLT {c} {s} 0 0 {-s} {c} 0 0 0 0 1 0 {x} {y} {z} 1)"


def torso_slt(x=0.0, y=0.0, z=0.0, heading_deg=0.0):
    """SimSpark NAO 胴体 TRF。ローカル +Y が正面・+X が右なので、正面 heading は Z 回転 heading-90°。"""
    return slt(x, y, z, heading_deg - 90.0)


PLAY_MODES = "BeforeKickOff KickOff_Left KickOff_Right PlayOn KickIn_Left"

HEADER_FULL = (
    f"((FieldLength 30)(FieldWidth 20)(play_modes {PLAY_MODES})(time 0)(team_left Alpha)"
    "(half 1)(score_left 0)(score_right 0)(play_mode 0))"
)


def agent_nodes(x, y, yaw, team="matLeft", unum=1):
    """胴体 TRF + メッシュ補正 TRF + StaticMesh（実機の並び）。"""
    return (
        f"(nd TRF {torso_slt(x, y, 0.38, yaw)}"
        f"(nd TRF {slt()}(nd StaticMesh (setVisible 1) (load models/naobody0.obj) (sSc 0.1 0.1 0.1)"
        f"(resetMaterials matNum{unum} {team} matType0 naowhite))))"
    )


BALL = f"(nd TRF {slt(0, 0, 0.04)}(nd StaticMesh (setVisible 1) (load models/soccerball.obj)))"
FIELD = f"(nd TRF {slt()}(nd StaticMesh (load models/naosoccerfield.obj)))"


def rsg(*nodes, header=HEADER_FULL):
    return f"{header}(RSG 0 1)({''.join(nodes)})"


def test_header_game_state():
    t = MonitorTracker()
    t.feed(rsg(FIELD))
    assert (t.time, t.half, t.score_left, t.score_right) == (0.0, 1, 0, 0)
    assert t.team_left == "Alpha" and t.team_right is None
    assert t.play_mode == "BeforeKickOff" and t.play_mode_index == 0


def test_header_only_message_updates_only_changed_keys():
    t = MonitorTracker()
    t.feed(rsg(FIELD))
    t.feed("((time 12.5)(play_mode 3)(score_right 2))")
    assert t.time == 12.5 and t.play_mode == "PlayOn" and t.score_right == 2
    assert t.score_left == 0 and t.team_left == "Alpha"  # 未送信キーは保持される
    assert t.messages == 2


def test_unknown_play_mode_index_gives_none_name():
    t = MonitorTracker()
    t.feed("((play_modes A B)(play_mode 9))")
    assert t.play_mode is None and t.play_mode_index == 9


def test_rsg_ball_and_agents_with_team_and_unum():
    t = MonitorTracker()
    t.feed(rsg(FIELD, BALL, agent_nodes(-3, 1, 90, "matLeft", 2), agent_nodes(4, -2, 180, "matRight", 7)))
    assert t.has_scene
    assert t.ball_position() == pytest.approx((0.0, 0.0, 0.04))
    left, right = t.agents()
    assert (left.team, left.unum, left.type) == ("Left", 2, 0)
    assert left.pos == pytest.approx((-3, 1, 0.38)) and left.yaw_deg == pytest.approx(90)
    assert (right.team, right.unum) == ("Right", 7)
    assert right.pos == pytest.approx((4, -2, 0.38)) and abs(right.yaw_deg) == pytest.approx(180)


@pytest.mark.parametrize("heading", [0.0, 90.0, -90.0, 180.0])
def test_agent_yaw_is_torso_forward_heading(heading):
    t = MonitorTracker()
    t.feed(rsg(FIELD, agent_nodes(0, 0, heading)))
    (agent,) = t.agents()
    diff = (agent.yaw_deg - heading + 180.0) % 360.0 - 180.0  # 180° と -180° を同一視する
    assert diff == pytest.approx(0.0, abs=1e-9)


def test_agent_placed_facing_plus_x_reports_zero_yaw():
    """実機: +x 向き（set_agent(rot=0) = (move .. -90)）の胴体 SLT は局所 +X=(0,-1)（右）, 局所 +Y=(1,0)（正面）。"""
    torso = "(SLT 0 -1 0 0 1 0 0 0 0 0 1 0 -3 0 0.38 1)"
    nodes = (
        f"(nd TRF {torso}(nd TRF {slt()}(nd StaticMesh (load models/naobody0.obj)"
        "(resetMaterials matNum1 matLeft matType0 naowhite))))"
    )
    t = MonitorTracker()
    t.feed(rsg(FIELD, nodes))
    (agent,) = t.agents()
    assert agent.yaw_deg == pytest.approx(0.0, abs=1e-9)


def test_world_position_composes_parent_transforms():
    nested = (
        f"(nd TRF {slt(10, 0, 0, 90)}"  # 親: (10,0,0) で 90° 回転
        f"(nd TRF {slt(1, 0, 0)}(nd StaticMesh (load models/soccerball.obj))))"  # 子: ローカル +x へ 1
    )
    t = MonitorTracker()
    t.feed(rsg(nested))
    assert t.ball_position() == pytest.approx((10.0, 1.0, 0.0))


def test_rds_diff_updates_transforms_by_position_and_keeps_unchanged_nodes():
    t = MonitorTracker()
    t.feed(rsg(FIELD, BALL, agent_nodes(-3, 1, 0)))
    # 差分: 先頭ノードは変化なし `(nd)`、ボールと選手の TRF だけ `(nd (SLT ..))`
    rds = (
        "((time 0.04)(play_mode 3))(RDS 0 1)("
        "(nd(nd StaticMesh))"
        f"(nd {slt(1.5, -0.5, 0.04)}(nd StaticMesh))"
        f"(nd {torso_slt(-2.5, 1.5, 0.38, 45)}(nd(nd StaticMesh))))"
    )
    t.feed(rds)
    assert t.time == 0.04 and t.play_mode == "PlayOn"
    assert t.ball_position() == pytest.approx((1.5, -0.5, 0.04))
    (agent,) = t.agents()
    assert agent.pos == pytest.approx((-2.5, 1.5, 0.38)) and agent.yaw_deg == pytest.approx(45)
    assert (agent.team, agent.unum) == ("Left", 1)  # 属性（メッシュ・マテリアル）は RSG のものを保持


def test_rds_appends_new_agent_node():
    t = MonitorTracker()
    t.feed(rsg(FIELD, BALL))
    t.feed(f"((time 1))(RDS 0 1)((nd)(nd){agent_nodes(0, 0, 0, 'matRight', 5)})")
    assert [(a.team, a.unum) for a in t.agents()] == [("Right", 5)]


def test_new_rsg_replaces_scene():
    t = MonitorTracker()
    t.feed(rsg(FIELD, BALL, agent_nodes(0, 0, 0)))
    t.feed(rsg(FIELD, BALL))
    assert t.agents() == []


def test_no_scene_before_rsg_and_missing_entities():
    t = MonitorTracker()
    t.feed("((time 0))")
    assert not t.has_scene and t.ball_position() is None and t.agents() == []


def test_nan_and_unknown_tags_are_tolerated():
    t = MonitorTracker()
    t.feed("((time nan)(unknown_key 1 2 3))(RSG 0 1)((nd Mystery (foo bar) (nd) ()))")
    assert t.time is not None and math.isnan(t.time)
    assert t.ball_position() is None


def test_rds_before_rsg_does_not_set_has_scene():
    t = MonitorTracker()
    t.feed("((time 0.02))(RDS 0 1)((nd(nd StaticMesh)))")
    assert not t.has_scene
    t.feed(rsg(FIELD, BALL))
    assert t.has_scene
