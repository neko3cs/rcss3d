"""観測・行動の契約（詰め替え・可動範囲・左右ミラー）。"""

import json

import numpy as np
import pytest

from rl import spec


def sample_obs(seed=0):
    return np.random.default_rng(seed).normal(size=spec.OBS_DIM).astype(np.float32)


def test_dimensions_and_joint_order():
    assert spec.OBS_DIM == 43 and spec.ACT_DIM == 22
    assert len(spec.JOINT_NAMES) == len(set(spec.JOINT_NAMES)) == 22
    assert spec.JOINT_NAMES[:2] == ("hj1", "hj2") and spec.JOINT_NAMES[-1] == "rlj6"


def test_internal_limits_are_symmetric_between_left_and_right():
    limits = dict(zip(spec.JOINT_NAMES, spec.JOINT_LIMITS_DEG))
    for name in spec.JOINT_NAMES:
        if name[0] in "lr" and name[1] in "la":
            other = ("r" if name[0] == "l" else "l") + name[1:]
            assert limits[name] == limits[other], name
    assert limits["rlj2"] == (-25, 45) and limits["raj2"] == (-1, 95) and limits["laj4"] == (-1, 90)


def test_neutral_pose_is_within_limits_and_mirror_symmetric():
    for value, (low, high) in zip(spec.NEUTRAL_DEG, spec.JOINT_LIMITS_DEG):
        assert low <= value <= high
    neutral = np.asarray(spec.NEUTRAL_DEG)
    assert np.allclose(spec.mirror_action(neutral), neutral)


def test_pack_observation_layout_and_scaling():
    joints = {name: float(i) for i, name in enumerate(spec.JOINT_NAMES)}
    left = (0.01, 0.02, 0.03, 1.0, 2.0, 30.0)
    obs = spec.pack_observation(joints, (10, 20, 30), (1, 2, 3), left, None, (0.5, -0.25, 1.0))

    assert obs.dtype == np.float32 and obs.shape == (spec.OBS_DIM,)
    assert obs[spec.OBS_JOINTS] == pytest.approx(np.arange(22) * np.pi / 180, abs=1e-6)
    assert obs[spec.OBS_GYRO] == pytest.approx([0.1, 0.2, 0.3])
    assert obs[spec.OBS_ACCEL] == pytest.approx([0.1, 0.2, 0.3])
    assert obs[spec.OBS_LEFT_FOOT] == pytest.approx([0.1, 0.2, 0.3, 0.02, 0.04, 0.6])
    assert not obs[spec.OBS_RIGHT_FOOT].any()  # 接触なしは 0
    assert obs[spec.OBS_TARGET] == pytest.approx([0.5, -0.25, 1.0])


def test_pack_observation_sanitizes_non_finite_missing_and_out_of_range_command():
    obs = spec.pack_observation({"hj1": float("nan")}, (float("inf"), 0, 0), (0, 0, 0), None, None, (5.0, -5.0, float("nan")))
    assert np.isfinite(obs).all()
    assert obs[spec.OBS_TARGET] == pytest.approx([1.0, -1.0, 0.0])


@pytest.mark.parametrize("bad", [dict(gyro=(1, 2)), dict(accel=(1, 2, 3, 4)), dict(target=(0, 0)), dict(left_foot=(1, 2, 3))])
def test_pack_observation_rejects_wrong_sizes(bad):
    args = dict(joints_deg={}, gyro=(0, 0, 0), accel=(0, 0, 0), left_foot=None, right_foot=None, target=(0, 0, 0)) | bad
    with pytest.raises(ValueError):
        spec.pack_observation(**args)


def test_action_zero_gives_neutral_and_extremes_are_clamped_to_limits():
    targets = spec.action_to_targets(np.zeros(spec.ACT_DIM))
    assert [targets[n] for n in spec.JOINT_NAMES] == list(spec.NEUTRAL_DEG)
    for value in (1.0, -1.0, 100.0, float("nan")):
        out = spec.action_to_targets(np.full(spec.ACT_DIM, value))
        for name, (low, high) in zip(spec.JOINT_NAMES, spec.JOINT_LIMITS_DEG):
            assert low <= out[name] <= high
    with pytest.raises(ValueError):
        spec.action_to_targets(np.zeros(3))


def test_action_targets_use_logical_coordinates_without_symmetry_inversion():
    action = np.zeros(spec.ACT_DIM)
    action[spec.JOINT_NAMES.index("rlj2")] = 0.5
    # rlj2 は符号反転 5 関節の 1 つだが、論理座標のここでは反転しない: 0 + 30 * 0.5 = +15 deg
    assert spec.action_to_targets(action)["rlj2"] == pytest.approx(15.0)


def test_mirror_is_an_involution_for_observations_and_actions():
    obs = np.stack([sample_obs(i) for i in range(4)])
    act = np.random.default_rng(1).uniform(-1, 1, size=(4, spec.ACT_DIM)).astype(np.float32)
    assert np.allclose(spec.mirror_observation(spec.mirror_observation(obs)), obs)
    assert np.allclose(spec.mirror_action(spec.mirror_action(act)), act)


def test_mirror_swaps_left_and_right_joints_and_negates_only_neck_yaw():
    obs = np.zeros(spec.OBS_DIM, dtype=np.float32)
    idx = spec.JOINT_NAMES.index
    obs[idx("llj3")], obs[idx("rlj4")], obs[idx("laj1")], obs[idx("raj3")] = 1, 2, 3, 4
    obs[idx("hj1")], obs[idx("hj2")] = 5, 6
    m = spec.mirror_observation(obs)
    assert (m[idx("rlj3")], m[idx("llj4")], m[idx("raj1")], m[idx("laj3")]) == (1, 2, 3, 4)
    assert (m[idx("llj3")], m[idx("rlj4")]) == (0, 0)
    assert (m[idx("hj1")], m[idx("hj2")]) == (-5, 6)


def test_mirror_swaps_feet_and_reflects_sensors_and_command():
    obs = spec.pack_observation({}, (1, 2, 3), (4, 5, 6), (1, 2, 3, 4, 5, 6), (7, 8, 9, 10, 11, 12), (0.5, 0.25, -0.75))
    m = spec.mirror_observation(obs)
    assert m[spec.OBS_GYRO] == pytest.approx(obs[spec.OBS_GYRO] * np.array((1, -1, -1)))
    assert m[spec.OBS_ACCEL] == pytest.approx(obs[spec.OBS_ACCEL] * np.array((-1, 1, 1)))
    foot_sign = np.array((-1, 1, 1, -1, 1, 1))
    assert m[spec.OBS_LEFT_FOOT] == pytest.approx(obs[spec.OBS_RIGHT_FOOT] * foot_sign)
    assert m[spec.OBS_RIGHT_FOOT] == pytest.approx(obs[spec.OBS_LEFT_FOOT] * foot_sign)
    assert m[spec.OBS_TARGET] == pytest.approx([0.5, -0.25, 0.75])


def test_mirror_accepts_torch_tensors_and_matches_numpy():
    torch = pytest.importorskip("torch")
    obs = np.stack([sample_obs(i) for i in range(3)])
    assert np.allclose(spec.mirror_observation(torch.as_tensor(obs)).numpy(), spec.mirror_observation(obs))


def test_contract_json_is_up_to_date():
    """.NET の `OnnxWalkContract` テストが読む contract.json が spec.py と一致する（古ければ `python src/tools/rl/spec.py`）。"""
    raw = spec.CONTRACT_PATH.read_bytes()
    assert json.loads(raw) == spec.contract_dict()
    assert b"\r" not in raw  # read_text は CRLF を LF に直してしまうため、バイト列で LF 改行を確認する
