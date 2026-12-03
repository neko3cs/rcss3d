"""`Rcss3dWalkEnv` を、サーバー・Docker なしの偽エージェント／偽モニターで検証する。"""

import math

import numpy as np
import pytest
from gymnasium.utils.env_checker import check_env

from rl import spec
from rl.agent_client import Sensors
from rl.env import GRAVITY, EnvConfig, MonitorGateway, Rcss3dWalkEnv, RewardWeights, TorsoPose

DT = spec.CONTROL_PERIOD


class FakeAgent:
    """目標角へ完全に追従する関節と、直立の加速度を返す。1 ステップごとにサーバー時刻を 0.02 s 進める。"""

    def __init__(self, accel=(0.0, 0.0, 9.81), left_foot=None, right_foot=None):
        self.accel, self.left_foot, self.right_foot = accel, left_foot, right_foot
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
        accel = self.accel(self.time) if callable(self.accel) else self.accel
        return Sensors(time=self.time, joints_deg=dict(joints), gyro=(0.0, 0.0, 0.0), accel=accel, left_foot=self.left_foot, right_foot=self.right_foot)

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

    def torso_pose(self):
        t = self.agent.time
        elapsed = t - self.origin_time
        z = self.z(t) if callable(self.z) else self.z
        pos = (self.origin[0] + self.velocity[0] * elapsed, self.origin[1] + self.velocity[1] * elapsed, z)
        return TorsoPose(t, pos, self.yaw0 + self.yaw_rate * elapsed)

    def close(self):
        self.closed = True


def make_env(command=(1.0, 0.0, 0.0), agent_kwargs=None, episode_steps=10, **monitor_kwargs):
    agent = FakeAgent(**(agent_kwargs or {}))
    monitor = FakeMonitor(agent, **monitor_kwargs)
    config = EnvConfig(stand_probability=0.0, command_low=command, command_high=command, settle_steps=3, episode_steps=episode_steps)
    return Rcss3dWalkEnv(agent, monitor, config), agent, monitor


def run_episode(env, max_steps=10_000):
    env.reset(seed=0)
    total, steps = 0.0, 0
    for _ in range(max_steps):
        _, reward, terminated, truncated, info = env.step(np.zeros(spec.ACT_DIM))
        total += reward
        steps += 1
        if terminated or truncated:
            return total, steps, info
    raise AssertionError("episode did not end")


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
    assert walk_info["velocity"][0] == pytest.approx(0.5, abs=1e-3) and walk_info["upright"]
    w, cfg = RewardWeights(), EnvConfig()
    posture = w.posture * (0.33 - cfg.fall_height) / (w.nominal_z - cfg.fall_height)
    assert walk_reward == pytest.approx(w.alive_bonus + posture + w.linear + w.yaw, abs=1e-3)
    assert walk_reward == pytest.approx(sum(walk_info["reward_terms"].values()))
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
    assert reward == pytest.approx(-RewardWeights().fall_penalty)  # 転倒ステップは生存・姿勢・速度報酬なし


def _diving_env(episode_steps=100):
    """前方へ 1.5 m/s で倒れ込む: 胴体が傾きながら沈み、約 0.4 s で転倒高さを割る。"""

    def tilt(t):
        return min(math.radians(80.0), t * math.radians(120.0))

    def accel(t):
        return (GRAVITY * math.sin(tilt(t)), 0.0, GRAVITY * math.cos(tilt(t)))

    def z(t):
        return 0.33 - 0.25 * t

    return make_env(agent_kwargs={"accel": accel}, velocity=(1.5, 0.0), z=z, episode_steps=episode_steps)[0]


def test_diving_forward_earns_far_less_than_walking_upright_or_even_standing():
    """倒れ込み局所解の数値検証: 速度を稼いで短時間で倒れるより、直立で歩く（あるいは立つ）ほうが明確に得。"""
    dive_total, dive_steps, dive_info = run_episode(_diving_env())
    walk_total, walk_steps, walk_info = run_episode(make_env(velocity=(0.5, 0.0), episode_steps=100)[0])
    stand_total, _, _ = run_episode(make_env(velocity=(0.0, 0.0), episode_steps=100)[0])

    assert dive_info["fell"] and dive_steps < 30
    assert not walk_info["fell"] and walk_steps == 100
    assert dive_total < 0.0
    assert walk_total > stand_total > dive_total + 50.0
    assert walk_total > dive_total + 150.0


def test_velocity_reward_is_gated_while_not_upright():
    # 胴体高さは十分でも 40° 傾いている（加速度の鉛直成分が小さい）→ 指令どおりの速度でも速度報酬 0
    tilted = (GRAVITY * math.sin(math.radians(40)), 0.0, GRAVITY * math.cos(math.radians(40)))
    env, *_ = make_env(agent_kwargs={"accel": tilted}, velocity=(0.5, 0.0))
    # 鉛直だが沈み込んでいる（upright_z 未満）→ 同じく 0
    sunk, *_ = make_env(velocity=(0.5, 0.0), z=0.27)
    for e in (env, sunk):
        e.reset(seed=0)
        e.step(np.zeros(spec.ACT_DIM))
        _, _, terminated, _, info = e.step(np.zeros(spec.ACT_DIM))
        assert not terminated and not info["upright"]
        assert info["velocity"][0] == pytest.approx(0.5, abs=1e-3)
        terms = info["reward_terms"]
        assert terms["tracking"] == 0.0 and terms["yaw_tracking"] == 0.0 and terms["single_support"] == 0.0
        assert terms["alive"] == RewardWeights().alive_bonus


def test_single_support_bonus_only_for_one_foot_contact_with_a_moving_command():
    foot = (0.0, 0.0, 0.0, 0.0, 0.0, 20.0)

    def bonus(command, left, right):
        env, *_ = make_env(command=command, agent_kwargs={"left_foot": left, "right_foot": right})
        env.reset(seed=0)
        return env.step(np.zeros(spec.ACT_DIM))[4]["reward_terms"]["single_support"]

    assert bonus((1.0, 0.0, 0.0), foot, None) == RewardWeights().single_support_bonus
    assert bonus((1.0, 0.0, 0.0), None, foot) == RewardWeights().single_support_bonus
    assert bonus((1.0, 0.0, 0.0), foot, foot) == 0.0  # 両足ベタ立ち
    assert bonus((1.0, 0.0, 0.0), (0.0, 0.0, 0.0, 0.0, 0.0, 0.5), None) == 0.0  # 足圧が閾値未満
    assert bonus((0.0, 0.0, 0.0), foot, None) == 0.0  # 静止指令


def test_action_rate_penalty_is_the_squared_norm_of_the_action_change():
    env, *_ = make_env()
    env.reset(seed=0)
    env.step(np.zeros(spec.ACT_DIM))
    info = env.step(np.full(spec.ACT_DIM, 0.5))[4]
    assert info["reward_terms"]["action_rate"] == pytest.approx(-RewardWeights().action_rate_penalty * spec.ACT_DIM * 0.25)


def test_forward_command_mode_generates_only_forward_commands():
    agent = FakeAgent()
    config = EnvConfig(command_mode="forward", stand_probability=1.0, settle_steps=1, episode_steps=40, command_change_steps=2)
    env = Rcss3dWalkEnv(agent, FakeMonitor(agent), config)
    commands = []
    for seed in range(5):
        commands.append(env.reset(seed=seed)[1]["command"])
        for _ in range(40):
            commands.append(env.step(np.zeros(spec.ACT_DIM))[4]["command"])
    commands = np.array(commands)
    assert np.all((commands[:, 0] >= 0.4) & (commands[:, 0] <= 1.0))
    assert np.all(commands[:, 1:] == 0.0)
    assert len(np.unique(commands[:, 0])) > 10


def test_omni_is_the_default_and_unknown_command_modes_are_rejected():
    assert EnvConfig().command_mode == "omni"
    with pytest.raises(ValueError):
        EnvConfig(command_mode="backward")


def test_reset_option_fixes_the_command_for_the_whole_episode():
    agent = FakeAgent()
    env = Rcss3dWalkEnv(agent, FakeMonitor(agent), EnvConfig(settle_steps=1, episode_steps=6, command_change_steps=2))
    _, info = env.reset(seed=0, options={"command": [0.7, 0.0, 2.0]})
    assert info["command"] == pytest.approx([0.7, 0.0, 1.0]) and info["torso_pos"] == pytest.approx((-3.0, 0.0, 0.33))
    for _ in range(6):
        assert env.step(np.zeros(spec.ACT_DIM))[4]["command"] == pytest.approx([0.7, 0.0, 1.0])
    assert not np.allclose(env.reset(seed=0)[1]["command"], [0.7, 0.0, 1.0])  # 次の reset では解除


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


def test_step_holds_previous_velocity_when_monitor_frame_is_unchanged():
    """モニター 25 Hz vs エージェント 50 Hz で同一時刻のフレームが続く奇数ステップでも速度が 0 に落ちない。"""
    agent = FakeAgent()

    class HalfRateMonitor(FakeMonitor):
        def torso_pose(self):
            # 0.04s 刻みでしか更新しない（奇数 0.02s ステップでは前回と同じ時刻・位置を返す）
            quantized = math.floor(self.agent.time / 0.04 + 1e-9) * 0.04
            pos = (self.origin[0] + self.velocity[0] * quantized, self.origin[1] + self.velocity[1] * quantized, self.z)
            return TorsoPose(quantized, pos, self.yaw0)

    monitor = HalfRateMonitor(agent, velocity=(0.5, 0.0))
    config = EnvConfig(stand_probability=0.0, command_low=(1, 0, 0), command_high=(1, 0, 0), settle_steps=2, episode_steps=10)
    env = Rcss3dWalkEnv(agent, monitor, config)
    env.reset(seed=0)
    # ステップ 1: 0.04 → 0.06（quantized = 0.04、更新なし）
    # ステップ 2: 0.06 → 0.08（quantized = 0.08、速度 0.5 を計測）
    # ステップ 3: 0.08 → 0.10（quantized = 0.08、更新なし → 0.5 を引き継ぐ）
    env.step(np.zeros(spec.ACT_DIM))
    _, _, _, _, even_info = env.step(np.zeros(spec.ACT_DIM))
    _, _, _, _, odd_info = env.step(np.zeros(spec.ACT_DIM))
    assert even_info["velocity"][0] == pytest.approx(0.5, abs=1e-3)
    assert odd_info["velocity"][0] == pytest.approx(0.5, abs=1e-3)


def test_monitor_gateway_drains_buffered_frames_and_returns_latest_pose():
    """MonitorGateway が実サーバーの MonitorClient.drain() と wait_until() を正しく使い分ける。"""
    from monitor.tests.test_client import FakeMonitorServer
    from monitor.tests.test_tracker import FIELD, agent_nodes, rsg

    # 試合時刻 0.04 のエージェント姿勢を送り、drain でブロックせず取得できることを確認
    server = FakeMonitorServer([rsg(FIELD, agent_nodes(-2.5, 0.5, 30, "matLeft", 2))])
    gw = MonitorGateway("127.0.0.1", server.port, unum=2, side="Left", timeout=2.0)
    try:
        gw.connect()
        pose = gw.torso_pose()
        assert pose.pos == pytest.approx((-2.5, 0.5, 0.38))
        assert pose.yaw_deg == pytest.approx(30.0)
        # 追加フレームが無くてもブロックせず同じ姿勢を返す（同期モードの奇数ステップ相当）
        assert gw.torso_pose() == pose
    finally:
        gw.close()
    server.join()


def test_tracking_reward_is_zero_when_standing_still_under_a_moving_command():
    """移動指令（forward = 1.0）下で静止していても tracking 報酬は厳密に 0、前進速度が出れば正になる（0 シフト）。"""

    def tracking(velocity):
        env, *_ = make_env(command=(1.0, 0.0, 0.0), velocity=velocity)
        env.reset(seed=0)
        env.step(np.zeros(spec.ACT_DIM))  # 速度の基準を作る
        _, _, terminated, _, info = env.step(np.zeros(spec.ACT_DIM))
        assert not terminated and info["upright"]
        return info["reward_terms"]["tracking"]

    assert tracking((0.0, 0.0)) == 0.0
    slow, matched = tracking((0.25, 0.0)), tracking((0.5, 0.0))
    assert 0.0 < slow < matched
    assert matched == pytest.approx(RewardWeights().linear)
