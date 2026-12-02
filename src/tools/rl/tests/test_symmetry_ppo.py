"""左右対称性拡張 PPO の煙テスト（短いロールアウト + 更新）と鏡像一致損失。"""

import numpy as np
import pytest
import torch

from rl import spec
from rl.symmetry import SymmetricPPO, symmetry_loss

SMALL = dict(n_steps=64, batch_size=32, n_epochs=1, device="cpu", seed=0)


def make_model(env, **kwargs):
    return SymmetricPPO("MlpPolicy", env, **(SMALL | kwargs))


def random_observations(n=64, seed=0):
    return torch.as_tensor(np.random.default_rng(seed).normal(size=(n, spec.OBS_DIM)).astype(np.float32))


def test_symmetry_loss_is_zero_for_a_constant_symmetric_policy():
    model = make_model(_env())
    with torch.no_grad():
        model.policy.action_net.weight.zero_()
        model.policy.action_net.bias.zero_()
    assert symmetry_loss(model.policy, random_observations()).item() == pytest.approx(0.0, abs=1e-12)


def test_symmetry_loss_is_positive_for_an_asymmetric_policy():
    model = make_model(_env())
    with torch.no_grad():
        model.policy.action_net.weight.mul_(30.0)
    assert symmetry_loss(model.policy, random_observations()).item() > 1e-3


def test_short_rollout_and_one_update_step_logs_symmetry_loss(random_env):
    model = make_model(random_env, symmetry_weight=1.0)
    before = [p.detach().clone() for p in model.policy.parameters()]

    model.learn(total_timesteps=64)

    assert model.num_timesteps == 64
    loss = model.logger.name_to_value["train/symmetry_loss"]
    assert np.isfinite(loss) and loss >= 0.0
    assert any(not torch.equal(b, p) for b, p in zip(before, model.policy.parameters()))


def test_symmetry_pass_makes_the_policy_more_mirror_consistent(random_env):
    model = make_model(random_env, symmetry_weight=1.0, symmetry_epochs=1, learning_rate=3e-3)
    with torch.no_grad():
        model.policy.action_net.weight.mul_(20.0)  # 意図的に非対称な出力を作る
    model.learn(total_timesteps=64)  # ロールアウトバッファを満たす
    obs = torch.as_tensor(model.rollout_buffer.observations.reshape(-1, spec.OBS_DIM))
    before = symmetry_loss(model.policy, obs).item()

    model.symmetry_epochs = 30
    model.symmetry_pass()

    assert symmetry_loss(model.policy, obs).item() < before * 0.5


def test_weight_zero_disables_the_extra_pass_and_negative_weight_is_rejected(random_env):
    model = make_model(random_env, symmetry_weight=0.0)
    model.learn(total_timesteps=64)
    assert "train/symmetry_loss" not in model.logger.name_to_value
    with pytest.raises(ValueError):
        make_model(random_env, symmetry_weight=-1.0)


def _env():
    from rl.tests.conftest import RandomObsEnv

    return RandomObsEnv()
