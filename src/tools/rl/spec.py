"""Python と .NET（`OnnxWalkSkill`）で共有する観測・行動の契約（float32）。

ONNX モデルは `obs`（形状 `[N, OBS_DIM]`）→ `action`（形状 `[N, ACT_DIM]`）の写像で、.NET 側の
`Rcss3d.Agent.Skill.OnnxWalkContract` / `OnnxWalkObservation` と 1 対 1 に一致させる。数値の一致は
`contract.json`（このモジュールから生成）を両言語のテストが検証する。

座標系: 関節角はすべて **論理座標（内部表現・deg）**。`rlj2`/`rlj6`/`raj2`/`laj3`/`laj4` の 5 関節の符号反転は
通信境界（.NET は `Communication/JointSymmetry.cs`、Python は `agent_client.py`）だけで行い、ここでは行わない。

観測ベクトル（`OBS_DIM = 45`）:

| 範囲 | 内容 | 変換 |
| --- | --- | --- |
| 0..22 | 関節角（`JOINT_NAMES` の順） | deg × `JOINT_OBS_SCALE`（= rad） |
| 22..25 | 胴体ジャイロ `GYR rt`（deg/s、サーバー胴体座標系 x = 右, y = 前, z = 上） | × `GYRO_OBS_SCALE` |
| 25..28 | 胴体加速度 `ACC a`（m/s²、同座標系） | × `ACCEL_OBS_SCALE` |
| 28..34 | 左足 `FRP lf`: 作用点 (cx, cy, cz)、力 (fx, fy, fz)。接触なしは全 0 | 点 × `FOOT_POINT_OBS_SCALE`、力 × `FOOT_FORCE_OBS_SCALE` |
| 34..40 | 右足 `FRP rf`（同上） | 同上 |
| 40..43 | 目標速度指令 (forward, sideways, turn)。各 [-1, 1] の速度比（`WalkCommand`） | なし |
| 43..45 | 歩行位相クロック (sin 2πφ, cos 2πφ)。φ ∈ [0, 1) は 2 ステップ（1 歩行周期）の位相 | なし |

位相 φ は前半 [0, 0.5) が左支持・右遊脚、後半 [0.5, 1) が右支持・左遊脚（.NET `WalkSkill.CurrentCyclePhase` と同じ）。
左右ミラーは位相の半周期シフト（φ + 0.5、すなわち (sin, cos) → (-sin, -cos)）に対応する。

行動ベクトル（`ACT_DIM = 22`、各 [-1, 1]）:
- 通常（`base_mode = "neutral"`）: `target_deg = clamp(NEUTRAL_DEG + ACTION_SCALE_DEG * a, 関節可動範囲)`。
- 残差（`base_mode = "ik_walk"`）: `target_deg = clamp(base_deg + RESIDUAL_ACTION_SCALE_DEG * a, 関節可動範囲)`。
  `base_deg` は解析的 IK 歩行（`ik_walk_base.IkWalkBase` / .NET `WalkSkill`）の目標角（首は `RESIDUAL_HEAD_SCALE_DEG`）。
目標角は P 制御（ゲイン `ACTION_GAIN`、速度上限 `MAX_JOINT_VELOCITY`）で関節速度へ変換される。

ボール相対位置は含めない（歩行センサーと速度指令に絞る）。タイプ 4 のつま先関節・`lf1`/`rf1` は契約外（つま先は 0° 固定）。
"""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Iterable, Mapping, Sequence

import numpy as np

# ---- 関節 ---------------------------------------------------------------------

JOINT_NAMES: tuple[str, ...] = (
    "hj1", "hj2",
    "laj1", "laj2", "laj3", "laj4",
    "raj1", "raj2", "raj3", "raj4",
    "llj1", "llj2", "llj3", "llj4", "llj5", "llj6",
    "rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6",
)
ACT_DIM = len(JOINT_NAMES)

# 軸が鏡像側と逆向きの関節。符号反転の適用は通信境界のみ（ここは可動範囲の換算にだけ使う）。
FLIPPED_JOINTS: frozenset[str] = frozenset({"rlj2", "rlj6", "raj2", "laj3", "laj4"})

# サーバー表現の可動範囲（deg、仕様 §1.4）。
_SERVER_RANGES_DEG: dict[str, tuple[float, float]] = {
    "hj1": (-120, 120), "hj2": (-45, 45),
    "laj1": (-120, 120), "laj2": (-1, 95), "laj3": (-120, 120), "laj4": (-90, 1),
    "raj1": (-120, 120), "raj2": (-95, 1), "raj3": (-120, 120), "raj4": (-1, 90),
    "llj1": (-90, 1), "llj2": (-25, 45), "llj3": (-25, 100), "llj4": (-130, 1), "llj5": (-45, 75), "llj6": (-45, 25),
    "rlj1": (-90, 1), "rlj2": (-45, 25), "rlj3": (-25, 100), "rlj4": (-130, 1), "rlj5": (-45, 75), "rlj6": (-25, 45),
}


def _internal_range(name: str) -> tuple[float, float]:
    low, high = _SERVER_RANGES_DEG[name]
    return (-high, -low) if name in FLIPPED_JOINTS else (low, high)


# 論理座標の可動範囲（deg）。.NET の `JointInfo.Min/Max` と一致する。
JOINT_LIMITS_DEG: tuple[tuple[float, float], ...] = tuple(_internal_range(n) for n in JOINT_NAMES)

# ---- 行動 ---------------------------------------------------------------------

# 行動 0 のときの直立姿勢（deg）。脚は起き上がりの中間姿勢（`GetUpParameters.Mid*`）、腕は歩行の構え（`WalkParameters.Arm*`）。
_NEUTRAL_BY_NAME: dict[str, float] = {
    "llj3": 20.0, "rlj3": 20.0,
    "llj4": -35.0, "rlj4": -35.0,
    "llj5": 20.0, "rlj5": 20.0,
    "laj1": -80.0, "raj1": -80.0,
    "laj2": 15.0, "raj2": 15.0,
    "laj3": 90.0, "raj3": 90.0,
    "laj4": 15.0, "raj4": 15.0,
}
NEUTRAL_DEG: tuple[float, ...] = tuple(_NEUTRAL_BY_NAME.get(n, 0.0) for n in JOINT_NAMES)

# 行動 ±1 に対応する偏差（deg）。左右で同じ値にする（ミラー対称性のため）。
ACTION_SCALE_DEG: tuple[float, ...] = tuple(20.0 if n.startswith("hj") else 30.0 for n in JOINT_NAMES)

# 残差学習（`base_mode = "ik_walk"`）で行動 ±1 に対応する IK 歩行目標角からの偏差（deg）。
RESIDUAL_ACTION_SCALE_DEG = 15.0
RESIDUAL_HEAD_SCALE_DEG = 10.0
RESIDUAL_SCALE_DEG: tuple[float, ...] = tuple(
    RESIDUAL_HEAD_SCALE_DEG if n.startswith("hj") else RESIDUAL_ACTION_SCALE_DEG for n in JOINT_NAMES
)

ACTION_GAIN = 0.4  # 目標角→速度の P ゲイン（(rad/s)/deg）。`WalkParameters.Gain` の既定と同じ
MAX_JOINT_VELOCITY = 6.0  # rad/s。`JointController` の既定上限
CONTROL_PERIOD = 0.02  # s（サーバー 50 Hz）

# ---- 観測 ---------------------------------------------------------------------

FOOT_NAMES: tuple[str, str] = ("lf", "rf")
FOOT_DIM = 6  # 足 1 本あたり: 作用点 3 + 力 3
OBS_JOINTS = slice(0, ACT_DIM)
OBS_GYRO = slice(22, 25)
OBS_ACCEL = slice(25, 28)
OBS_LEFT_FOOT = slice(28, 28 + FOOT_DIM)
OBS_RIGHT_FOOT = slice(34, 34 + FOOT_DIM)
OBS_TARGET = slice(40, 43)
OBS_PHASE = slice(43, 45)
OBS_DIM = 45

# `base_mode = "neutral"` のときの位相クロックの周期（s、1 歩行周期 = 2 ステップ）。.NET `OnnxWalkContract.NeutralPhasePeriod` と同じ。
NEUTRAL_PHASE_PERIOD_S = 0.52

JOINT_OBS_SCALE = math.pi / 180.0
GYRO_OBS_SCALE = 0.01
ACCEL_OBS_SCALE = 0.1
FOOT_POINT_OBS_SCALE = 10.0
FOOT_FORCE_OBS_SCALE = 0.02

# 速度指令 1.0 に対応する参照速度（前後 m/s・左右 m/s・旋回 deg/s）。学習時の報酬計算にだけ使う。
CMD_REFERENCE_VELOCITY: tuple[float, float, float] = (0.5, 0.25, 60.0)

Foot = Sequence[float]  # (cx, cy, cz, fx, fy, fz)


def _finite(value: float) -> float:
    number = float(value)
    return number if math.isfinite(number) else 0.0


def pack_observation(
    joints_deg: Mapping[str, float],
    gyro: Iterable[float],
    accel: Iterable[float],
    left_foot: Foot | None,
    right_foot: Foot | None,
    target: Iterable[float],
    phase: float = 0.0,
) -> np.ndarray:
    """センサー値を契約どおりの float32 観測（`OBS_DIM`）へ詰める。欠損・非有限値は 0（位相は非有限なら 0 とみなす）。"""
    obs = np.zeros(OBS_DIM, dtype=np.float64)
    for i, name in enumerate(JOINT_NAMES):
        obs[i] = _finite(joints_deg.get(name, 0.0)) * JOINT_OBS_SCALE
    obs[OBS_GYRO] = [_finite(v) * GYRO_OBS_SCALE for v in _triple(gyro, "gyro")]
    obs[OBS_ACCEL] = [_finite(v) * ACCEL_OBS_SCALE for v in _triple(accel, "accel")]
    for block, foot in ((OBS_LEFT_FOOT, left_foot), (OBS_RIGHT_FOOT, right_foot)):
        if foot is not None:
            values = [_finite(v) for v in foot]
            if len(values) != FOOT_DIM:
                raise ValueError(f"foot must have {FOOT_DIM} components, got {len(values)}")
            obs[block] = [v * FOOT_POINT_OBS_SCALE for v in values[:3]] + [v * FOOT_FORCE_OBS_SCALE for v in values[3:]]
    obs[OBS_TARGET] = [min(1.0, max(-1.0, _finite(v))) for v in _triple(target, "target")]
    angle = 2.0 * math.pi * _finite(phase)
    obs[OBS_PHASE] = (math.sin(angle), math.cos(angle))
    return obs.astype(np.float32)


def _triple(values: Iterable[float], name: str) -> list[float]:
    items = list(values)
    if len(items) != 3:
        raise ValueError(f"{name} must have 3 components, got {len(items)}")
    return items


def action_to_targets_deg(
    action: Iterable[float],
    base_pose_deg: Mapping[str, float] | None = None,
    residual: bool = False,
) -> dict[str, float]:
    """行動（[-1, 1] にクリップ）を論理座標の目標角（deg、可動範囲内）へ変換する。非有限値は 0。

    `base_pose_deg` は行動 0 に対応する基準姿勢（省略時・欠けた関節は `NEUTRAL_DEG`）。倍率は `residual=False` なら
    `ACTION_SCALE_DEG`、`residual=True`（IK 歩行への残差）なら `RESIDUAL_SCALE_DEG`。
    """
    values = np.asarray(list(action), dtype=np.float64)
    if values.shape != (ACT_DIM,):
        raise ValueError(f"action must have {ACT_DIM} components, got shape {values.shape}")
    scale = RESIDUAL_SCALE_DEG if residual else ACTION_SCALE_DEG
    targets: dict[str, float] = {}
    for i, name in enumerate(JOINT_NAMES):
        a = min(1.0, max(-1.0, _finite(values[i])))
        base = NEUTRAL_DEG[i] if base_pose_deg is None else _finite(base_pose_deg.get(name, NEUTRAL_DEG[i]))
        low, high = JOINT_LIMITS_DEG[i]
        targets[name] = min(high, max(low, base + scale[i] * a))
    return targets


def action_to_targets(action: Iterable[float]) -> dict[str, float]:
    """中立姿勢基準の `action_to_targets_deg`（`base_mode = "neutral"`）。"""
    return action_to_targets_deg(action)


# ---- 左右ミラー（符号付き置換）--------------------------------------------------
# 論理座標では左右同名の関節が同じ値になるとき鏡像姿勢になる（.NET の FK テストで検証）。例外は首ヨー `hj1`（符号反転）。
# センサーは胴体座標系 x = 右 の鏡映: ジャイロ（擬ベクトル）は (gx, -gy, -gz)、加速度・足の点/力（極ベクトル）は (-x, y, z)。
# 速度指令は sideways・turn の符号反転。位相クロックは半周期シフト（(sin, cos) → (-sin, -cos)）。


def _joint_mirror() -> tuple[np.ndarray, np.ndarray]:
    index = np.arange(ACT_DIM)
    sign = np.ones(ACT_DIM)
    for i, name in enumerate(JOINT_NAMES):
        if name[0] == "l" or name[0] == "r":
            other = ("r" if name[0] == "l" else "l") + name[1:]
            index[i] = JOINT_NAMES.index(other)
    sign[JOINT_NAMES.index("hj1")] = -1.0
    return index, sign


def _obs_mirror() -> tuple[np.ndarray, np.ndarray]:
    index = np.arange(OBS_DIM)
    sign = np.ones(OBS_DIM)
    joint_index, joint_sign = _joint_mirror()
    index[OBS_JOINTS], sign[OBS_JOINTS] = joint_index, joint_sign
    sign[OBS_GYRO] = (1.0, -1.0, -1.0)
    sign[OBS_ACCEL] = (-1.0, 1.0, 1.0)
    left, right = np.arange(28, 34), np.arange(34, 40)
    index[left], index[right] = right, left
    foot_sign = np.array((-1.0, 1.0, 1.0, -1.0, 1.0, 1.0))
    sign[28:34], sign[34:40] = foot_sign, foot_sign
    sign[OBS_TARGET] = (1.0, -1.0, -1.0)
    sign[OBS_PHASE] = (-1.0, -1.0)
    return index, sign


ACT_MIRROR_INDEX, ACT_MIRROR_SIGN = _joint_mirror()
OBS_MIRROR_INDEX, OBS_MIRROR_SIGN = _obs_mirror()


def mirror_observation(obs):
    """左右を入れ替えた観測。最後の軸が `OBS_DIM` の numpy 配列・torch テンソルに使える（自己逆変換）。"""
    return _apply_mirror(obs, OBS_MIRROR_INDEX, OBS_MIRROR_SIGN)


def mirror_action(action):
    """左右を入れ替えた行動。最後の軸が `ACT_DIM` の numpy 配列・torch テンソルに使える（自己逆変換）。"""
    return _apply_mirror(action, ACT_MIRROR_INDEX, ACT_MIRROR_SIGN)


def _apply_mirror(x, index: np.ndarray, sign: np.ndarray):
    if hasattr(x, "index_select"):  # torch.Tensor（torch への依存を避けるため属性で判定）
        import torch

        return x.index_select(-1, torch.as_tensor(index, device=x.device)) * torch.as_tensor(sign, dtype=x.dtype, device=x.device)
    array = np.asarray(x)
    return array[..., index] * sign.astype(array.dtype if array.dtype.kind == "f" else np.float64)


# ---- 契約 JSON（.NET テストとの一致検証用）---------------------------------------


def contract_dict() -> dict:
    """.NET の `OnnxWalkContract` が一致すべき値一式。"""
    return {
        "obsDim": OBS_DIM,
        "actDim": ACT_DIM,
        "jointNames": list(JOINT_NAMES),
        "footNames": list(FOOT_NAMES),
        "neutralDeg": list(NEUTRAL_DEG),
        "actionScaleDeg": list(ACTION_SCALE_DEG),
        "residual_action_scale_deg": RESIDUAL_ACTION_SCALE_DEG,
        "residual_head_scale_deg": RESIDUAL_HEAD_SCALE_DEG,
        "neutralPhasePeriod": NEUTRAL_PHASE_PERIOD_S,
        "jointLimitsDeg": [list(r) for r in JOINT_LIMITS_DEG],
        "actionGain": ACTION_GAIN,
        "maxJointVelocity": MAX_JOINT_VELOCITY,
        "jointObsScale": JOINT_OBS_SCALE,
        "gyroObsScale": GYRO_OBS_SCALE,
        "accelObsScale": ACCEL_OBS_SCALE,
        "footPointObsScale": FOOT_POINT_OBS_SCALE,
        "footForceObsScale": FOOT_FORCE_OBS_SCALE,
        "offsets": {"joints": 0, "gyro": 22, "accel": 25, "leftFoot": 28, "rightFoot": 34, "target": 40, "phase": 43},
    }


CONTRACT_PATH = Path(__file__).with_name("contract.json")


def contract_json() -> str:
    return json.dumps(contract_dict(), indent=2) + "\n"


if __name__ == "__main__":  # `python src/tools/rl/spec.py` で contract.json を再生成する
    CONTRACT_PATH.write_text(contract_json(), encoding="utf-8", newline="\n")
    print(f"Wrote {CONTRACT_PATH}")
