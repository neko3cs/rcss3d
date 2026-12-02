"""rl テスト共通のフィクスチャ。"""

import gymnasium as gym
import numpy as np
import pytest

from rl.spec import ACT_DIM, OBS_DIM


class RandomObsEnv(gym.Env):
    """ランダムな観測を返し、固定長で打ち切る空の環境（PPO の煙テスト用）。"""

    observation_space = gym.spaces.Box(-np.inf, np.inf, shape=(OBS_DIM,), dtype=np.float32)
    action_space = gym.spaces.Box(-1.0, 1.0, shape=(ACT_DIM,), dtype=np.float32)

    def __init__(self, episode_steps=16):
        super().__init__()
        self._episode_steps = episode_steps
        self._t = 0

    def _obs(self):
        return self.np_random.normal(size=OBS_DIM).astype(np.float32)

    def reset(self, *, seed=None, options=None):
        super().reset(seed=seed)
        self._t = 0
        return self._obs(), {}

    def step(self, action):
        self._t += 1
        return self._obs(), float(-np.square(action).mean()), False, self._t >= self._episode_steps, {}


@pytest.fixture
def random_env():
    return RandomObsEnv()
