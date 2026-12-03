"""解析的 IK 歩行（`IkWalkBase`、.NET `WalkSkill` の移植）: 可動域・位相・パラメータ読み込み・左右対称性・IK の整合。"""

import json
from pathlib import Path

import numpy as np
import pytest

from rl import spec
from rl.ik_walk_base import IkWalkBase, RobotLinks, WalkParams, ankle_position, solve_leg_ik

PRESET = Path(__file__).resolve().parents[4] / "presets" / "cmaes" / "walk_type0.json"
DT = spec.CONTROL_PERIOD


def run(base, command, seconds, start=0.0, joints=None):
    frames = []
    for i in range(int(round(seconds / DT))):
        frames.append(base.step(start + i * DT, command, joints))
    return frames


def test_default_parameters_match_the_dotnet_type0_values():
    p = WalkParams.for_robot_type(0)
    assert p.stance_ankle_z == pytest.approx(-0.115 - 0.8 * 0.22)
    assert p.foot_x_offset == pytest.approx(-0.01)
    assert p.foot_y_offset == pytest.approx(0.055 * 1.15)
    assert (p.step_period, p.step_height, p.sway_amplitude, p.max_step_x) == pytest.approx((0.30, 0.03, 0.025, 0.04))
    assert WalkParams.for_robot_type(1).step_period == 0.32


def test_preset_json_overrides_only_the_listed_parameters():
    data = json.loads(PRESET.read_text(encoding="utf-8"))
    base = IkWalkBase(PRESET)
    assert base.params.step_period == pytest.approx(data["stepPeriod"])
    assert base.params.max_step_x == pytest.approx(data["maxStepX"])
    assert base.params.foot_pitch_deg == pytest.approx(data["footPitchDeg"])
    assert base.params.max_turn_deg == WalkParams.for_robot_type(0).max_turn_deg  # 記載なしは既定値


@pytest.mark.parametrize("overrides", [{"unknown": 1.0}, {"stepPeriod": "fast"}, {"stepPeriod": float("nan")}, {"stepPeriod": 0.0}])
def test_invalid_overrides_are_rejected(overrides):
    with pytest.raises(ValueError):
        WalkParams.for_robot_type(0).with_overrides(overrides)


@pytest.mark.parametrize("command", [(1.0, 0.0, 0.0), (-1.0, 0.5, 0.0), (0.0, -1.0, 1.0), (0.5, 0.5, -1.0), (0.0, 0.0, 0.0)])
@pytest.mark.parametrize("params_path", [None, PRESET])
def test_all_targets_are_within_joint_limits(command, params_path):
    base = IkWalkBase(params_path)
    for targets, phase in run(base, command, 4.0):
        assert list(targets) == list(spec.JOINT_NAMES)
        for name, (low, high) in zip(spec.JOINT_NAMES, spec.JOINT_LIMITS_DEG):
            assert low <= targets[name] <= high and np.isfinite(targets[name]), name
        assert 0.0 <= phase < 1.0


def test_phase_is_zero_during_startup_then_advances_over_two_steps():
    base = IkWalkBase()
    p = base.params
    phases = [phase for _, phase in run(base, (1.0, 0.0, 0.0), p.startup_duration + 4 * p.step_period)]
    startup = int(round(p.startup_duration / DT))
    assert all(phase == 0.0 for phase in phases[:startup])
    walking = phases[startup:]
    # 1 歩行周期（2 ステップ）で 1 周する: 1 サイクルあたり DT / (2 * step_period) ずつ進み、周期境界で巻き戻る
    increments = np.diff(walking)
    wraps = np.sum(increments < 0)
    assert wraps == 1
    assert np.allclose(increments[increments > 0], DT / (2 * p.step_period), atol=1e-9)


def test_first_half_of_the_cycle_swings_the_right_leg_and_second_half_the_left():
    base = IkWalkBase()
    p = base.params
    for i in range(int(round((p.startup_duration + 6 * p.step_period) / DT))):
        _, phase = base.step(i * DT, (1.0, 0.0, 0.0))
        if base.step_index >= 0:
            assert base.swing_leg == ("right" if phase < 0.5 else "left")


def test_reset_restarts_the_startup_and_phase():
    base = IkWalkBase()
    run(base, (1.0, 0.0, 0.0), 2.0)
    assert base.step_index > 0 and base.gait_scale > 0
    base.reset()
    assert base.step_index == -1 and base.gait_scale == 0.0 and base.current_command == (0.0, 0.0, 0.0)
    assert base.step(10.0, (1.0, 0.0, 0.0))[1] == 0.0  # リセット後の最初の時刻から起動し直す


def test_command_ramps_after_the_gait_is_up():
    base = IkWalkBase()
    p = base.params
    run(base, (1.0, 0.0, 0.0), p.startup_duration + p.gait_ramp_steps * p.step_period + DT)
    assert base.gait_scale == 1.0
    assert base.current_command[0] == pytest.approx(p.command_ramp_per_step)


def test_straight_walking_is_left_right_symmetric_over_half_a_cycle():
    """直進指令では、定常状態で半周期ずらした姿勢が左右ミラーになる。"""
    base = IkWalkBase()
    p = base.params
    frames = run(base, (1.0, 0.0, 0.0), p.startup_duration + 12 * p.step_period)
    period = int(round(2 * p.step_period / DT))
    half = period // 2
    assert period == 2 * half  # 既定 0.30 s → 15 サイクル/ステップ
    targets_a = np.array([frames[-period][0][n] for n in spec.JOINT_NAMES])
    targets_b = np.array([frames[-period + half][0][n] for n in spec.JOINT_NAMES])
    assert np.allclose(spec.mirror_action(targets_a), targets_b, atol=1e-6)


def test_turning_left_and_right_are_mirror_images():
    left_base, right_base = IkWalkBase(), IkWalkBase()
    p = left_base.params
    left = run(left_base, (0.3, 0.4, 0.6), p.startup_duration + 16 * p.step_period)
    right = run(right_base, (0.3, -0.4, -0.6), p.startup_duration + 16 * p.step_period)
    half = int(round(p.step_period / DT))  # 左旋回の遊脚（左）と右旋回の遊脚（右）は 1 ステップずれる
    for i in range(len(left) - 4 * half, len(left) - half):
        a = np.array([left[i][0][n] for n in spec.JOINT_NAMES])
        b = np.array([right[i + half][0][n] for n in spec.JOINT_NAMES])
        assert np.allclose(spec.mirror_action(a), b, atol=1e-6)


def test_ik_reaches_the_target_ankle_position():
    links = RobotLinks.nao(0)
    for side, y in (("left", 0.06), ("right", -0.06)):
        target = (0.0, y, -0.28)
        angles = solve_leg_ik(links, side, target)
        legs = [angles[n] for n in sorted(angles)]
        assert ankle_position(links, side, legs) == pytest.approx(target, abs=1e-3)


def test_startup_lowers_from_the_measured_leg_height_to_the_stance():
    base = IkWalkBase()
    joints = {"llj3": 0.0, "rlj3": 0.0}  # 脚を伸ばした姿勢（伸展率上限でクランプされる）
    first, _ = base.step(0.0, (0.0, 0.0, 0.0), joints)
    frames = run(base, (0.0, 0.0, 0.0), base.params.startup_duration + DT, start=DT)
    knees = [first["llj4"]] + [f[0]["llj4"] for f in frames]
    assert knees[0] > knees[-1]  # 膝を曲げて中腰へ
    assert frames[-1][0]["llj4"] == pytest.approx(frames[-2][0]["llj4"], abs=1e-9)  # 起動後は姿勢が一定（足踏みなし）
