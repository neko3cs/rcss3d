"""解析的 IK 全方位歩行（.NET `WalkSkill` / `WalkParameters` / `Kinematics.SolveLegIK`）の Python 移植。

残差学習（`base_mode = "ik_walk"`）のベース方策として、サーバー時刻と速度指令から 22 関節の目標角（論理座標・deg）と
2 ステップ周期の歩行位相 φ ∈ [0, 1)（前半: 左支持・右遊脚、後半: 右支持・左遊脚）を返す。

座標系は FCP 準拠の胴体座標系（x = 前, y = 左, z = 上、m）。関節角はすべて論理座標で、`JointSymmetry` の
5 関節符号反転は通信境界（`agent_client.py`）だけが行う。ここでは反転しない。
"""

from __future__ import annotations

import json
import math
import re
from dataclasses import dataclass, fields, replace
from pathlib import Path
from typing import Mapping, Sequence

import numpy as np

from .spec import JOINT_LIMITS_DEG, JOINT_NAMES

# ---- リンク長（.NET `RobotLinkParams.Nao`）---------------------------------------


@dataclass(frozen=True)
class RobotLinks:
    """異種タイプごとのリンク長（m）。値と意味は .NET `RobotLinkParams` と同じ。"""

    hip_offset_y: float = 0.055
    torso_to_hip_x: float = -0.01
    torso_to_hip_z: float = -0.115
    hip_to_thigh_z: float = 0.04
    thigh_to_knee_z: float = 0.08
    upper_leg_depth: float = 0.005
    knee_to_shank_z: float = 0.045
    shank_to_ankle_z: float = 0.055
    ankle_to_foot_x: float = 0.03
    ankle_to_foot_z: float = -0.04

    @property
    def upper_leg_height(self) -> float:
        return self.hip_to_thigh_z + self.thigh_to_knee_z

    @property
    def upper_leg_length(self) -> float:
        return math.sqrt(self.upper_leg_height**2 + self.upper_leg_depth**2)

    @property
    def lower_leg_length(self) -> float:
        return self.knee_to_shank_z + self.shank_to_ankle_z

    @staticmethod
    def nao(type_id: int = 0) -> "RobotLinks":
        if not 0 <= type_id <= 4:
            raise ValueError(f"robot type must be 0-4, got {type_id}")
        standard = RobotLinks()
        if type_id == 1:
            return replace(standard, hip_to_thigh_z=0.05832, shank_to_ankle_z=0.07332)
        if type_id == 3:
            return replace(standard, hip_offset_y=0.072954143, hip_to_thigh_z=0.067868424, shank_to_ankle_z=0.082868424)
        if type_id == 4:
            return replace(standard, ankle_to_foot_x=0.012241172)
        return standard


# ---- 歩行パラメータ（.NET `WalkParameters`）---------------------------------------

STANDARD_LEG_LENGTH = 0.22
STANCE_LEG_RATIO = 0.80
FOOT_CENTER_AHEAD_OF_HIP = 0.02


@dataclass(frozen=True)
class WalkParams:
    """.NET `WalkParameters` と同じ意味・単位の歩行パラメータ（JSON キーは camelCase）。"""

    stance_ankle_z: float
    foot_x_offset: float
    foot_y_offset: float
    foot_pitch_deg: float
    step_period: float
    step_height: float
    sway_amplitude: float
    max_step_x: float
    max_step_y: float
    max_turn_deg: float
    command_ramp_per_step: float
    startup_duration: float
    gait_ramp_steps: int
    arm_pitch_deg: float
    arm_roll_deg: float
    arm_yaw_deg: float
    elbow_deg: float
    arm_swing_deg: float
    gain: float

    @staticmethod
    def for_robot_type(type_id: int = 0) -> "WalkParams":
        links = RobotLinks.nao(type_id)
        leg_length = links.upper_leg_height + links.lower_leg_length
        leg_scale = leg_length / STANDARD_LEG_LENGTH
        return WalkParams(
            stance_ankle_z=links.torso_to_hip_z - STANCE_LEG_RATIO * leg_length,
            foot_x_offset=FOOT_CENTER_AHEAD_OF_HIP - links.ankle_to_foot_x,
            foot_y_offset=links.hip_offset_y * 1.15,
            foot_pitch_deg=0.0,
            step_period=0.32 if type_id in (1, 3) else 0.30,
            step_height=0.03,
            sway_amplitude=0.025 * links.hip_offset_y / 0.055,
            max_step_x=0.04 * leg_scale,
            max_step_y=0.03,
            max_turn_deg=20.0,
            command_ramp_per_step=0.2,
            startup_duration=0.6,
            gait_ramp_steps=2,
            arm_pitch_deg=-80.0,
            arm_roll_deg=15.0,
            arm_yaw_deg=90.0,
            elbow_deg=15.0,
            arm_swing_deg=15.0,
            gain=0.40,
        )

    def with_overrides(self, overrides: Mapping[str, float]) -> "WalkParams":
        """camelCase キーの部分上書き（.NET `SkillParameterFiles.Parse` と同じく未知キー・非有限値はエラー）。"""
        by_camel = {_camel(f.name): f for f in fields(self)}
        changes: dict[str, float | int] = {}
        for key, value in overrides.items():
            if key not in by_camel:
                raise ValueError(f"Unknown parameter '{key}'.")
            if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
                raise ValueError(f"Parameter '{key}' must be a finite number.")
            field = by_camel[key]
            changes[field.name] = int(value) if field.type in (int, "int") else float(value)
        result = replace(self, **changes)
        if result.step_period <= 0.0 or result.startup_duration < 0.0 or result.gait_ramp_steps < 1:
            raise ValueError("stepPeriod must be positive, startupDuration non-negative and gaitRampSteps >= 1")
        return result

    @staticmethod
    def load(path: str | Path, robot_type: int = 0) -> "WalkParams":
        """JSON（例: `presets/cmaes/walk_type0.json`）を読み、タイプ既定値へ部分上書きする。"""
        data = json.loads(Path(path).read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            raise ValueError("The top-level JSON value must be an object.")
        return WalkParams.for_robot_type(robot_type).with_overrides(data)


def _camel(name: str) -> str:
    return re.sub(r"_([a-z])", lambda m: m.group(1).upper(), name)


# ---- 運動学（.NET `Kinematics`）---------------------------------------------------

_LEG_JOINTS = {"left": ("llj1", "llj2", "llj3", "llj4", "llj5", "llj6"), "right": ("rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6")}
_LIMITS = dict(zip(JOINT_NAMES, JOINT_LIMITS_DEG))
_INV_SQRT2 = 1.0 / math.sqrt(2.0)


def _rot_x(rad: float) -> np.ndarray:
    s, c = math.sin(rad), math.cos(rad)
    return np.array(((1.0, 0.0, 0.0), (0.0, c, -s), (0.0, s, c)))


def _rot_y(rad: float) -> np.ndarray:
    s, c = math.sin(rad), math.cos(rad)
    return np.array(((c, 0.0, s), (0.0, 1.0, 0.0), (-s, 0.0, c)))


def _rot_z(rad: float) -> np.ndarray:
    s, c = math.sin(rad), math.cos(rad)
    return np.array(((c, -s, 0.0), (s, c, 0.0), (0.0, 0.0, 1.0)))


def _axis_angle(axis: Sequence[float], deg: float) -> np.ndarray:
    """右手系の軸回り回転（列ベクトル規約、Rodrigues）。"""
    k = np.asarray(axis, dtype=np.float64)
    k = k / np.linalg.norm(k)
    rad = math.radians(deg)
    kx = np.array(((0.0, -k[2], k[1]), (k[2], 0.0, -k[0]), (-k[1], k[0], 0.0)))
    return np.eye(3) + math.sin(rad) * kx + (1.0 - math.cos(rad)) * (kx @ kx)


def ankle_position(links: RobotLinks, side: str, angles_deg: Sequence[float]) -> np.ndarray:
    """脚の順運動学による胴体基準の足首位置（m）。.NET `Kinematics.LegToTorso(...).AnklePosition` と同じ。"""
    left = side == "left"
    y = 1.0 if left else -1.0
    hip = np.array((links.torso_to_hip_x, y * links.hip_offset_y, links.torso_to_hip_z))
    yaw_pitch_axis = (0.0, _INV_SQRT2, -_INV_SQRT2) if left else (0.0, _INV_SQRT2, _INV_SQRT2)
    roll_axis = (1.0, 0.0, 0.0) if left else (-1.0, 0.0, 0.0)
    pitch_axis = (0.0, -1.0, 0.0)
    p = np.array((0.0, 0.0, -links.lower_leg_length))  # 足首原点を膝座標系へ（足首ピッチの回転は原点を動かさない）
    p = _axis_angle(pitch_axis, angles_deg[3]) @ p + np.array((links.upper_leg_depth, 0.0, -links.upper_leg_height))
    p = _axis_angle(pitch_axis, angles_deg[2]) @ p
    p = _axis_angle(roll_axis, angles_deg[1]) @ p
    return _axis_angle(yaw_pitch_axis, angles_deg[0]) @ p + hip


def solve_leg_ik(
    links: RobotLinks,
    side: str,
    ankle: Sequence[float],
    foot_yaw_deg: float = 0.0,
    foot_pitch_deg: float = 0.0,
    foot_roll_deg: float = 0.0,
) -> dict[str, float]:
    """脚の解析的逆運動学（.NET `Kinematics.SolveLegIK`）。関節名 → 角度（deg・論理座標・可動域でクランプ済み）。"""
    sign = -1.0 if side == "left" else 1.0
    px = ankle[0] - links.torso_to_hip_x
    py = ankle[1] + sign * links.hip_offset_y
    pz = ankle[2] - links.torso_to_hip_z
    yaw = math.radians(foot_yaw_deg)
    px, py = math.cos(yaw) * px + math.sin(yaw) * py, -math.sin(yaw) * px + math.cos(yaw) * py

    upper, lower = links.upper_leg_length, links.lower_leg_length
    dist = max(math.sqrt(px * px + py * py + pz * pz), 1e-6)
    knee_extra = math.atan(links.upper_leg_depth / links.upper_leg_height)
    knee = _safe_acos((upper * upper + lower * lower - dist * dist) / (2 * upper * lower)) + knee_extra
    foot_angle = _safe_acos((lower * lower + dist * dist - upper * upper) / (2 * lower * dist))

    knee_angle = math.pi - knee
    foot_pitch = foot_angle - math.atan2(px, math.sqrt(py * py + pz * pz))
    foot_roll = math.atan(py / min(-0.05, pz)) * -sign

    m = _rot_y(foot_pitch - knee_angle) @ _rot_x(-sign * foot_roll) @ _rot_z(yaw) @ _rot_x(math.radians(-45.0 * sign))
    hip_roll = math.pi / 4 - sign * math.asin(min(1.0, max(-1.0, m[1, 2])))
    hip_pitch = -math.atan2(m[0, 2], m[2, 2])
    hip_yaw = sign * math.atan2(m[1, 0], m[1, 1])

    values = (
        math.degrees(hip_yaw),
        math.degrees(hip_roll),
        math.degrees(hip_pitch),
        math.degrees(-knee_angle),
        math.degrees(foot_pitch) - foot_pitch_deg,
        math.degrees(foot_roll) - foot_roll_deg * sign,
    )
    return {name: _clamp_joint(name, value) for name, value in zip(_LEG_JOINTS[side], values)}


def _safe_acos(value: float) -> float:
    return math.acos(min(1.0, max(-1.0, value)))


def _clamp_joint(name: str, degrees: float) -> float:
    low, high = _LIMITS[name]
    return min(high, max(low, degrees))


# ---- 歩行（.NET `WalkSkill`）------------------------------------------------------

STARTUP_MAX_EXTENSION = 0.96
STARTUP_MIN_EXTENSION = 0.60
SWING_MOVE_START = 0.1
SWING_MOVE_END = 0.9


@dataclass(frozen=True)
class _FootOffset:
    x: float = 0.0
    y: float = 0.0
    yaw_deg: float = 0.0

    def lerp(self, to: "_FootOffset", t: float) -> "_FootOffset":
        return _FootOffset(self.x + (to.x - self.x) * t, self.y + (to.y - self.y) * t, self.yaw_deg + (to.yaw_deg - self.yaw_deg) * t)


def _cosine_blend(s: float) -> float:
    return (1.0 - math.cos(math.pi * min(1.0, max(0.0, s)))) / 2.0


def _finite(value: float, default: float = 0.0) -> float:
    number = float(value)
    return number if math.isfinite(number) else default


def _normalize_command(command: Sequence[float]) -> tuple[float, float, float]:
    values = [min(1.0, max(-1.0, _finite(v))) for v in command]
    if len(values) != 3:
        raise ValueError(f"command must have 3 components, got {len(values)}")
    return values[0], values[1], values[2]


def _move_towards(current: tuple[float, ...], target: tuple[float, ...], max_delta: float) -> tuple[float, float, float]:
    out = [c + min(max_delta, max(-max_delta, t - c)) for c, t in zip(current, target)]
    return out[0], out[1], out[2]


class IkWalkBase:
    """.NET `WalkSkill` と同じ解析的 IK 歩行。`step` はサーバー時刻と速度指令から目標角と歩行位相を返す。"""

    def __init__(self, params_path: Path | None = None, robot_type: int = 0) -> None:
        self.links = RobotLinks.nao(robot_type)
        self.params = WalkParams.load(params_path, robot_type) if params_path is not None else WalkParams.for_robot_type(robot_type)
        self.reset()

    def reset(self) -> None:
        """位相・ランプ・速度指令を初期化する（次の `step` から中腰への移行をやり直す）。"""
        self._start_time: float | None = None
        self._start_ankle_z = 0.0
        self._step_index = -1
        self._left_start = self._right_start = self._left_end = self._right_end = _FootOffset()
        self.target_command: tuple[float, float, float] = (0.0, 0.0, 0.0)
        self.current_command: tuple[float, float, float] = (0.0, 0.0, 0.0)
        self.gait_scale = 0.0
        self.step_phase = 0.0
        self.swing_leg: str | None = None

    @property
    def step_index(self) -> int:
        return self._step_index

    @property
    def cycle_phase(self) -> float:
        """2 ステップ周期の位相 [0, 1)（.NET `WalkSkill.CurrentCyclePhase`）。足踏み開始前は 0。"""
        if self._step_index < 0:
            return 0.0
        return ((self._step_index % 2) + self.step_phase) / 2.0 % 1.0

    def step(
        self,
        sim_time: float,
        command: Sequence[float],
        joints_deg: Mapping[str, float] | None = None,
    ) -> tuple[dict[str, float], float]:
        """`(targets_deg, phase)` を返す。`joints_deg`（現在の関節角）は起動時の腰の高さの推定にだけ使う（省略時は脚を伸ばした高さ）。"""
        p = self.params
        self.target_command = _normalize_command(command)
        now = _finite(sim_time, self._start_time if self._start_time is not None else 0.0)
        if self._start_time is None:
            self._start_time = now
            self._start_ankle_z = self._initial_ankle_z(joints_deg)
        elapsed = max(0.0, now - self._start_time)

        left = right = _FootOffset()
        left_lift = right_lift = sway = 0.0
        if elapsed < p.startup_duration:
            ankle_z = self._start_ankle_z + (p.stance_ankle_z - self._start_ankle_z) * _cosine_blend(elapsed / p.startup_duration)
            self.step_phase = 0.0
            self.swing_leg = None
        else:
            step_time = (elapsed - p.startup_duration) / p.step_period
            index = math.floor(step_time)
            if index > self._step_index:
                self._begin_step(index)
            phase = min(1.0, max(0.0, step_time - index)) if index == self._step_index else self.step_phase
            self.step_phase = phase
            ankle_z = p.stance_ankle_z

            swing_blend = _cosine_blend((phase - SWING_MOVE_START) / (SWING_MOVE_END - SWING_MOVE_START))
            swing_left = self.swing_leg == "left"
            left = self._left_start.lerp(self._left_end, swing_blend if swing_left else phase)
            right = self._right_start.lerp(self._right_end, phase if swing_left else swing_blend)

            sin_phase = math.sin(math.pi * phase)
            lift = p.step_height * self.gait_scale * sin_phase * sin_phase
            left_lift = lift if swing_left else 0.0
            right_lift = 0.0 if swing_left else lift
            sway = p.sway_amplitude * self.gait_scale * sin_phase * (-1.0 if swing_left else 1.0)

        base_x = self.links.torso_to_hip_x + p.foot_x_offset
        left_ankle = (base_x + left.x, p.foot_y_offset + left.y - sway, ankle_z + left_lift)
        right_ankle = (base_x + right.x, -p.foot_y_offset + right.y - sway, ankle_z + right_lift)

        targets: dict[str, float] = {"hj1": 0.0, "hj2": 0.0}
        targets.update(solve_leg_ik(self.links, "left", left_ankle, left.yaw_deg, p.foot_pitch_deg))
        targets.update(solve_leg_ik(self.links, "right", right_ankle, right.yaw_deg, p.foot_pitch_deg))
        targets.update(self._arms(left.x, right.x))
        ordered = {name: _clamp_joint(name, targets[name]) for name in JOINT_NAMES}
        return ordered, self.cycle_phase

    # ---- 内部 -----------------------------------------------------------------
    def _begin_step(self, index: int) -> None:
        p = self.params
        self._left_start, self._right_start = self._left_end, self._right_end
        self._update_command_and_gait()

        swing = "right" if index % 2 == 0 else "left"
        swing_sign = 1.0 if swing == "left" else -1.0
        forward, sideways, turn_ratio = self.current_command
        step_x = forward * p.max_step_x
        step_y = sideways * p.max_step_y
        turn = turn_ratio * p.max_turn_deg
        open_y = step_y / 2.0 if step_y * swing_sign > 0.0 else 0.0
        open_yaw = turn / 2.0 if turn * swing_sign > 0.0 else 0.0

        swing_end = _FootOffset(step_x / 2.0, open_y, open_yaw)
        support_end = _FootOffset(-step_x / 2.0, -open_y, -open_yaw)
        self._left_end, self._right_end = (swing_end, support_end) if swing == "left" else (support_end, swing_end)
        self._step_index = index
        self.swing_leg = swing

    def _update_command_and_gait(self) -> None:
        p = self.params
        gait_delta = 1.0 / p.gait_ramp_steps
        moving = any(v != 0.0 for v in self.target_command) or any(v != 0.0 for v in self.current_command)
        if not moving:
            self.gait_scale = max(0.0, self.gait_scale - gait_delta)
        elif self.gait_scale < 1.0:
            self.gait_scale = min(1.0, self.gait_scale + gait_delta)
        else:
            self.current_command = _move_towards(self.current_command, self.target_command, p.command_ramp_per_step)

    def _arms(self, left_foot_x: float, right_foot_x: float) -> dict[str, float]:
        p = self.params
        half_step = p.max_step_x / 2.0

        def swing(foot_x: float) -> float:
            return p.arm_swing_deg * min(1.0, max(-1.0, foot_x / half_step)) if half_step > 0.0 else 0.0

        return {
            "laj1": p.arm_pitch_deg - swing(left_foot_x),
            "raj1": p.arm_pitch_deg - swing(right_foot_x),
            "laj2": p.arm_roll_deg,
            "raj2": p.arm_roll_deg,
            "laj3": p.arm_yaw_deg,
            "raj3": p.arm_yaw_deg,
            "laj4": p.elbow_deg,
            "raj4": p.elbow_deg,
        }

    def _initial_ankle_z(self, joints_deg: Mapping[str, float] | None) -> float:
        links = self.links
        reach = links.upper_leg_length + links.lower_leg_length
        lowest = links.torso_to_hip_z - STARTUP_MAX_EXTENSION * reach
        highest = links.torso_to_hip_z - STARTUP_MIN_EXTENSION * reach
        if joints_deg is None:
            return lowest
        heights = [
            ankle_position(links, side, [_finite(joints_deg.get(name, 0.0)) for name in _LEG_JOINTS[side]])[2] for side in ("left", "right")
        ]
        measured = (heights[0] + heights[1]) / 2.0
        return min(highest, max(lowest, measured)) if math.isfinite(measured) else lowest
