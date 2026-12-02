"""`Rcss3dWalkEnv` を、サーバー・Docker なしの偽エージェント／偽モニターで検証する。"""

import math

import numpy as np
import pytest
from gymnasium.utils.env_checker import check_env

from rl import spec
from rl.agent_client import Sensors
from rl.env import EnvConfig, Rcss3dWalkEnv, TorsoPose

DT = spec.CONTROL_PERIOD


class FakeAgent:
    """目標角へ完全に追従する関節と、直立の加速度を返す。1 ステップごとにサーバー時刻を 0.02 s 進める。"""

    def __init__(self):
        self.time = 0.0
        self.connects = 0
        self.closed = False
        self.targets = []

    def connect(self):
        self.connects += 1
        return self._sensors({})

    def step(self, targets):
        self.time = round(self.time + DT, 6)
        self.targets.append(dict(targets))
        return self._sensors(targets)

    def _sensors(self, joints):
        return Sensors(time=self.time, joints_deg=dict(joints), gyro=(0.0, 0.0, 0.0), accel=(0.0, 0.0, 9.81))

    def close(self):
        self.closed = True


class FakeMonitor:
    """エージェントの時刻に合わせて、一定の速度で動く胴体を返す。"""

    def __init__(self, agent, velocity=(0.0, 0.0), yaw_rate=0.0, yaw=None, z=0.33):
        self.agent, self.velocity, self.yaw_rate, self.fixed_yaw, self.z = agent, velocity, yaw_rate, yaw, z
        self.yaw0 = 0.0
        self.placed = []
        self.connects = 0
        self.closed = False
        self.origin_time = 0.0
        self.origin = (0.0, 0.0)

    def connect(self):
        self.connects += 1

    def reset_agent(self, unum, side, xy, yaw_deg, z):
        self.placed.append((unum, side, xy, yaw_deg, z))
        self.origin, self.yaw0 = xy, yaw_deg if self.fixed_yaw is None else self.fixed_yaw

    def torso_pose(self, min_time=None):
        t = self.agent.time if min_time is None else min_time
        elapsed = t - self.origin_time
        pos = (self.origin[0] + self.velocity[0] * elapsed, self.origin[1] + self.velocity[1] * elapsed, self.z)
        return TorsoPose(t, pos, self.yaw0 + self.yaw_rate * elapsed)

    def close(self):
        self.closed = True


def make_env(command=(1.0, 0.0, 0.0), **monitor_kwargs):
    agent = FakeAgent()
    monitor = FakeMonitor(agent, **monitor_kwargs)
    config = EnvConfig(stand_probability=0.0, command_low=command, command_high=command, settle_steps=3, episode_steps=10)
    return Rcss3dWalkEnv(agent, monitor, config), agent, monitor


def test_reset_connects_once_places_agent_settles_and_returns_contract_observation():
    env, agent, monitor = make_env()
    obs, info = env.reset(seed=0)
    env.reset(seed=1)

    assert agent.connects == 1 and monitor.connects == 1
    assert monitor.placed[0] == (2, "Left", (-3.0, 0.0), 0.0, 0.4)
    assert len(agent.targets) == 6  # settle_steps × 2 回の reset
    assert agent.targets[0] == spec.action_to_targets(np.zeros(spec.ACT_DIM))
    assert obs.shape == (spec.OBS_DIM,) and obs.dtype == np.float32 and env.observation_space.contains(obs)
    assert obs[spec.OBS_TARGET] == pytest.approx([1.0, 0.0, 0.0])
    assert info["command"] == pytest.approx([1.0, 0.0, 0.0])


def test_step_sends_clipped_targets_within_limits_even_for_non_finite_actions():
    env, agent, _ = make_env()
    env.reset(seed=0)
    env.step(np.full(spec.ACT_DIM, np.nan))
    assert agent.targets[-1] == spec.action_to_targets(np.zeros(spec.ACT_DIM))
    env.step(np.full(spec.ACT_DIM, 50.0))
    for name, (low, high) in zip(spec.JOINT_NAMES, spec.JOINT_LIMITS_DEG):
        assert low <= agent.targets[-1][name] <= high


def test_tracking_the_command_earns_more_reward_than_standing_still():
    walking, *_ = make_env(velocity=(0.5, 0.0))
    standing, *_ = make_env(velocity=(0.0, 0.0))
    rewards = []
    for env in (walking, standing):
        env.reset(seed=0)
        env.step(np.zeros(spec.ACT_DIM))  # 速度の基準を作る
        _, reward, terminated, truncated, info = env.step(np.zeros(spec.ACT_DIM))
        assert not terminated and not truncated
        rewards.append((reward, info))
    (walk_reward, walk_info), (stand_reward, _) = rewards
    assert walk_info["velocity"][0] == pytest.approx(0.5, abs=1e-3)
    cfg = EnvConfig()
    assert walk_reward == pytest.approx(cfg.w_linear + cfg.w_yaw + cfg.w_alive, abs=1e-3)
    assert walk_reward > stand_reward


def test_velocity_is_measured_in_the_body_frame():
    # 向き 90° の胴体が世界 +y へ 0.5 m/s で動く → 胴体座標では前進 0.5
    env, *_ = make_env(velocity=(0.0, 0.5), yaw=90.0)
    env.reset(seed=0)
    env.step(np.zeros(spec.ACT_DIM))
    _, _, _, _, info = env.step(np.zeros(spec.ACT_DIM))
    assert info["velocity"][0] == pytest.approx(0.5, abs=1e-3) and info["velocity"][1] == pytest.approx(0.0, abs=1e-3)


def test_turn_command_rewards_matching_yaw_rate_across_the_wrap_around():
    env, *_ = make_env(command=(0.0, 0.0, 1.0), yaw=170.0, yaw_rate=60.0)  # 170° → 190°（= -170°）をまたぐ
    env.reset(seed=0)
    for _ in range(30):
        _, reward, *_ , info = env.step(np.zeros(spec.ACT_DIM))
        assert info["yaw_rate"] == pytest.approx(60.0, abs=0.5)
    assert reward > 1.0


def test_fall_terminates_with_penalty():
    env, *_ = make_env(z=0.1)
    env.reset(seed=0)
    _, reward, terminated, truncated, info = env.step(np.zeros(spec.ACT_DIM))
    assert terminated and not truncated and info["fell"]
    assert reward < 0.0  # 罰則が追従報酬を上回る


def test_episode_is_truncated_at_episode_steps_and_command_is_resampled():
    agent = FakeAgent()
    monitor = FakeMonitor(agent)
    config = EnvConfig(stand_probability=0.0, settle_steps=1, episode_steps=6, command_change_steps=3)
    env = Rcss3dWalkEnv(agent, monitor, config)
    _, info = env.reset(seed=3)
    first = info["command"]
    commands = []
    flags = []
    for _ in range(6):
        _, _, terminated, truncated, info = env.step(np.zeros(spec.ACT_DIM))
        commands.append(info["command"])
        flags.append((terminated, truncated))
    assert flags == [(False, False)] * 5 + [(False, True)]
    assert not np.allclose(commands[2], first) and np.allclose(commands[0], first)
    assert all(config.command_low[i] <= first[i] <= config.command_high[i] for i in range(3))


def test_close_closes_both_links_and_gymnasium_checker_passes():
    env, agent, monitor = make_env()
    check_env(env, skip_render_check=True)
    env.close()
    assert agent.closed and monitor.closed
    assert math.isfinite(env.reset(seed=0)[0].sum())  # 再 reset で再接続できる
    assert agent.connects == 2
