"""rcssserver3d 上で速度指令に追従して歩く `gymnasium.Env`（`Rcss3dWalkEnv`）。

エージェントポート 3100（`AgentLink`: センサー取得と関節速度指令）とモニターポート 3200（`MonitorLink`: 配置リセットと
胴体位置の真値）を使う。両リンクは Protocol で注入できるため、単体テストは偽リンクでサーバーなしに動く。

- 観測・行動: `spec` の契約どおり（観測 43 次元、行動 22 次元 [-1, 1]）。
- 報酬（`RewardWeights`）: 生存ボーナス＋直立姿勢報酬＋**直立中だけ**与える有界な速度追従報酬（ガウス型）
  ＋速度指令中の片足支持ボーナス − 胴体の傾き − 行動の変化量 `||a_t - a_{t-1}||²`。転倒は終了＋大きな罰則。
  直立ゲート（胴体高さ `upright_z` 以上かつ加速度の鉛直成分 `min_upright_acc_z` 以上）により、前方へ倒れ込みながら
  前進して速度報酬を稼ぐ局所解（docs/learning.md §5.4）を構造的に塞ぐ。
- 速度指令（`command_mode`）: `"omni"` は全方位ランダム（従来どおり）、`"forward"` は前進のみ（カリキュラムのフェーズ 1 用）。
- 終了: モニターの胴体高さが `fall_height` 未満なら転倒（terminated）、`episode_steps` で打ち切り（truncated）。
"""

from __future__ import annotations

import math
from dataclasses import dataclass, field
from typing import Mapping, Protocol

import gymnasium as gym
import numpy as np

from .agent_client import AgentClient, Sensors
from .spec import (
    ACT_DIM,
    CMD_REFERENCE_VELOCITY,
    CONTROL_PERIOD,
    OBS_DIM,
    action_to_targets,
    pack_observation,
)

GRAVITY = 9.81


@dataclass(frozen=True)
class TorsoPose:
    """モニターポートで得た胴体の真値。位置は m、向きは deg（反時計回りが正）。"""

    time: float | None
    pos: tuple[float, float, float]
    yaw_deg: float


class AgentLink(Protocol):
    def connect(self) -> Sensors: ...
    def step(self, targets_deg: Mapping[str, float]) -> Sensors: ...
    def close(self) -> None: ...


class MonitorLink(Protocol):
    def connect(self) -> None: ...
    def reset_agent(self, unum: int, side: str, xy: tuple[float, float], yaw_deg: float, z: float) -> None: ...
    def torso_pose(self) -> TorsoPose: ...
    def close(self) -> None: ...


class MonitorGateway:
    """`monitor.MonitorClient` を `MonitorLink` として使う実装。"""

    def __init__(self, host: str = "localhost", port: int = 3200, unum: int = 2, side: str = "Left", timeout: float = 10.0) -> None:
        from monitor import MonitorClient

        self._client = MonitorClient(host, port, timeout=timeout)
        self._unum, self._side = unum, side
        self._timeout = timeout

    def connect(self) -> None:
        self._client.connect()
        self._client.wait_for_scene(self._timeout)

    def reset_agent(self, unum: int, side: str, xy: tuple[float, float], yaw_deg: float, z: float) -> None:
        self._client.set_play_mode("PlayOn")
        self._client.set_agent(unum, side, (xy[0], xy[1], z), rot=yaw_deg)

    def _find_me(self, tracker):
        return next((a for a in tracker.agents() if a.team == self._side and a.unum == self._unum), None)

    def torso_pose(self) -> TorsoPose:
        """到着済みのモニターフレームをすべて取り込み、自分の最新の胴体姿勢を返す。

        モニターは既定 25 Hz（エージェント 50 Hz の 2 ステップに 1 回）かつ試合時刻を使うため、
        エージェントのシミュレーション時刻とは突き合わせず、到着済みフレームをノンブロッキングで吸い上げる。
        初回スポーン直後など自分が未出現のときだけタイムアウト付きで待機する。
        """
        tracker = self._client.drain()
        me = self._find_me(tracker)
        if me is None:
            tracker = self._client.wait_until(lambda t: self._find_me(t) is not None, timeout=self._timeout)
            me = self._find_me(tracker)
            assert me is not None
        return TorsoPose(tracker.time, me.pos, me.yaw_deg)

    def close(self) -> None:
        self._client.close()


COMMAND_MODES = ("forward", "omni")


@dataclass(frozen=True)
class RewardWeights:
    """報酬の各項の重みと直立ゲートの閾値。"""

    alive_bonus: float = 0.4  # 毎ステップの生存報酬
    posture: float = 0.3  # 直立姿勢報酬（胴体高さ × 鉛直度、0〜1）の重み
    linear: float = 3.0  # 並進速度追従（ガウス型、0〜1）の重み
    yaw: float = 0.5  # 旋回速度追従（ガウス型、0〜1）の重み
    tilt: float = 0.5  # 胴体の傾き（水平加速度² / g²）の罰則
    action_rate_penalty: float = 0.005  # ||a_t - a_{t-1}||² の罰則
    single_support_bonus: float = 0.25  # 速度指令中・直立中に片足だけ接地しているときのボーナス
    fall_penalty: float = 30.0  # 転倒時の終端罰則（正の値を差し引く）
    linear_sigma2: float = 0.25  # (m/s)²
    yaw_sigma2: float = 0.25  # 参照旋回速度で正規化した二乗誤差
    upright_z: float = 0.28  # これ以上の胴体高さ（m）を直立とみなす
    min_upright_acc_z: float = 0.8 * GRAVITY  # 加速度の鉛直成分（m/s²）がこれ以上なら直立（約 37° 以内）
    nominal_z: float = 0.35  # 姿勢報酬が満点になる胴体高さ（m）
    contact_force: float = 1.0  # 足圧の鉛直成分（N）がこれを超えれば接地
    moving_command: float = 0.1  # ||cmd|| がこれを超えれば「動け」という指令


@dataclass(frozen=True)
class EnvConfig:
    team: str = "RL"
    unum: int = 2
    side: str = "Left"
    start_xy: tuple[float, float] = (-3.0, 0.0)
    start_yaw_deg: float = 0.0
    start_z: float = 0.4
    episode_steps: int = 500  # 10 秒
    settle_steps: int = 25  # リセット後に中立姿勢で落ち着かせるサイクル数
    fall_height: float = 0.25  # 胴体高さ（m）がこれ未満なら転倒
    command_change_steps: int = 250
    stand_probability: float = 0.2  # 速度指令を 0 にする確率
    command_mode: str = "omni"  # "forward" | "omni"
    command_low: tuple[float, float, float] = (-0.3, -0.3, -0.5)  # omni の指令範囲
    command_high: tuple[float, float, float] = (1.0, 0.3, 0.5)
    forward_range: tuple[float, float] = (0.4, 1.0)  # forward の前進指令範囲（横・旋回は 0）
    reward: RewardWeights = field(default_factory=RewardWeights)

    def __post_init__(self) -> None:
        if self.command_mode not in COMMAND_MODES:
            raise ValueError(f"command_mode must be one of {COMMAND_MODES}, got {self.command_mode!r}")


def _wrap_deg(angle: float) -> float:
    return (angle + 180.0) % 360.0 - 180.0


class Rcss3dWalkEnv(gym.Env):
    metadata = {"render_modes": []}

    def __init__(self, agent: AgentLink | None = None, monitor: MonitorLink | None = None, config: EnvConfig | None = None) -> None:
        super().__init__()
        self.config = config or EnvConfig()
        self._agent: AgentLink = agent or AgentClient(team=self.config.team, unum=self.config.unum)
        self._monitor: MonitorLink = monitor or MonitorGateway(unum=self.config.unum, side=self.config.side)
        self.observation_space = gym.spaces.Box(-np.inf, np.inf, shape=(OBS_DIM,), dtype=np.float32)
        self.action_space = gym.spaces.Box(-1.0, 1.0, shape=(ACT_DIM,), dtype=np.float32)
        self._connected = False
        self._sensors = Sensors()
        self._pose: TorsoPose | None = None
        self._last_velocity: tuple[float, float] = (0.0, 0.0)
        self._last_yaw_rate: float = 0.0
        self._command = np.zeros(3)
        self._prev_action = np.zeros(ACT_DIM)
        self._steps = 0

    # ---- gymnasium API ---------------------------------------------------------
    def reset(self, *, seed: int | None = None, options: dict | None = None):
        super().reset(seed=seed)
        self._ensure_connected()
        cfg = self.config
        self._monitor.reset_agent(cfg.unum, cfg.side, cfg.start_xy, cfg.start_yaw_deg, cfg.start_z)
        neutral = action_to_targets(np.zeros(ACT_DIM))
        for _ in range(cfg.settle_steps):
            self._sensors = self._agent.step(neutral)
        self._pose = self._monitor.torso_pose()
        self._last_velocity = (0.0, 0.0)
        self._last_yaw_rate = 0.0
        self._prev_action = np.zeros(ACT_DIM)
        self._steps = 0
        command = (options or {}).get("command")
        self._fixed_command = None if command is None else np.clip(np.asarray(command, dtype=np.float64), -1.0, 1.0)
        self._command = self._sample_command()
        return self._observation(), {"command": self._command.copy(), "torso_pos": self._pose.pos, "yaw_deg": self._pose.yaw_deg}

    def step(self, action):
        cfg = self.config
        action = np.clip(np.nan_to_num(np.asarray(action, dtype=np.float64), nan=0.0), -1.0, 1.0)
        self._sensors = self._agent.step(action_to_targets(action))
        previous = self._pose
        pose = self._monitor.torso_pose()
        self._pose = pose
        self._steps += 1

        if previous is not None and previous.time is not None and pose.time is not None and pose.time <= previous.time:
            # モニター 25 Hz vs エージェント 50 Hz で新しいモニターフレームがまだ届いていないステップは直前の速度を引き継ぐ。
            velocity, yaw_rate = self._last_velocity, self._last_yaw_rate
        else:
            velocity, yaw_rate = self._velocities(previous, pose)
            self._last_velocity, self._last_yaw_rate = velocity, yaw_rate
        fell = pose.pos[2] < cfg.fall_height
        terms = self._reward_terms(velocity, yaw_rate, action, pose.pos[2], fell)
        reward = sum(terms.values())
        self._prev_action = action
        if not fell and self._steps % cfg.command_change_steps == 0:
            self._command = self._sample_command()
        truncated = not fell and self._steps >= cfg.episode_steps
        info = {
            "velocity": velocity,
            "yaw_rate": yaw_rate,
            "command": self._command.copy(),
            "fell": fell,
            "upright": self._is_upright(pose.pos[2]),
            "torso_pos": pose.pos,
            "yaw_deg": pose.yaw_deg,
            "reward_terms": terms,
        }
        return self._observation(), float(reward), bool(fell), bool(truncated), info

    def close(self) -> None:
        if self._connected:
            self._agent.close()
            self._monitor.close()
            self._connected = False

    # ---- 内部 -----------------------------------------------------------------
    def _ensure_connected(self) -> None:
        if not self._connected:
            self._monitor.connect()
            self._sensors = self._agent.connect()
            self._connected = True

    def _sample_command(self) -> np.ndarray:
        cfg = self.config
        if self._fixed_command is not None:
            return self._fixed_command.copy()
        if cfg.command_mode == "forward":
            return np.array([self.np_random.uniform(*cfg.forward_range), 0.0, 0.0])
        if self.np_random.random() < cfg.stand_probability:
            return np.zeros(3)
        return self.np_random.uniform(cfg.command_low, cfg.command_high)

    def _observation(self) -> np.ndarray:
        s = self._sensors
        return pack_observation(s.joints_deg, s.gyro, s.accel, s.left_foot, s.right_foot, self._command)

    @staticmethod
    def _velocities(previous: TorsoPose | None, pose: TorsoPose) -> tuple[tuple[float, float], float]:
        """胴体座標系（x = 前, y = 左）の並進速度（m/s）と旋回速度（deg/s）を位置の差分から求める。"""
        if previous is None:
            return (0.0, 0.0), 0.0
        dt = CONTROL_PERIOD
        if previous.time is not None and pose.time is not None and pose.time > previous.time:
            dt = pose.time - previous.time
        vx_world = (pose.pos[0] - previous.pos[0]) / dt
        vy_world = (pose.pos[1] - previous.pos[1]) / dt
        yaw = math.radians(pose.yaw_deg)
        forward = math.cos(yaw) * vx_world + math.sin(yaw) * vy_world
        left = -math.sin(yaw) * vx_world + math.cos(yaw) * vy_world
        return (forward, left), _wrap_deg(pose.yaw_deg - previous.yaw_deg) / dt

    def _is_upright(self, torso_z: float) -> bool:
        w = self.config.reward
        return torso_z >= w.upright_z and self._sensors.accel[2] >= w.min_upright_acc_z

    def _foot_contacts(self) -> tuple[bool, bool]:
        threshold = self.config.reward.contact_force
        return tuple(foot is not None and len(foot) >= 6 and foot[5] > threshold for foot in (self._sensors.left_foot, self._sensors.right_foot))

    def _reward_terms(self, velocity: tuple[float, float], yaw_rate: float, action: np.ndarray, torso_z: float, fell: bool) -> dict[str, float]:
        """報酬の内訳。合計がそのステップの報酬になる。"""
        cfg, w = self.config, self.config.reward
        ax, ay, az = self._sensors.accel
        upright = not fell and self._is_upright(torso_z)

        tracking = yaw_tracking = single_support = 0.0
        if upright:  # 直立ゲート: 倒れ込み・沈み込み中の前進には速度報酬を一切与えない
            ref = self._command * np.asarray(CMD_REFERENCE_VELOCITY)
            linear_error = (velocity[0] - ref[0]) ** 2 + (velocity[1] - ref[1]) ** 2
            yaw_error = ((yaw_rate - ref[2]) / CMD_REFERENCE_VELOCITY[2]) ** 2
            ref_norm2 = float(ref[0] * ref[0] + ref[1] * ref[1])
            if ref_norm2 > 1e-6:
                # 移動指令時に静止 (v = 0) のまま報酬を得られないよう、v = 0 の値を差し引いて [0, 1] 正規化
                zero_val = math.exp(-ref_norm2 / w.linear_sigma2)
                tracking = w.linear * max(0.0, (math.exp(-linear_error / w.linear_sigma2) - zero_val) / max(1e-6, 1.0 - zero_val))
            else:
                tracking = w.linear * math.exp(-linear_error / w.linear_sigma2)
            yaw_tracking = w.yaw * math.exp(-yaw_error / w.yaw_sigma2)
            left, right = self._foot_contacts()
            if float(np.linalg.norm(self._command)) > w.moving_command and left != right:
                single_support = w.single_support_bonus

        height = min(1.0, max(0.0, (torso_z - cfg.fall_height) / (w.nominal_z - cfg.fall_height)))
        verticality = min(1.0, max(0.0, az / GRAVITY))
        return {
            "alive": 0.0 if fell else w.alive_bonus,
            "posture": 0.0 if fell else w.posture * height * verticality,
            "tracking": tracking,
            "yaw_tracking": yaw_tracking,
            "single_support": single_support,
            "tilt": -w.tilt * (ax * ax + ay * ay) / (GRAVITY * GRAVITY),
            "action_rate": -w.action_rate_penalty * float(np.sum((action - self._prev_action) ** 2)),
            "fall": -w.fall_penalty if fell else 0.0,
        }
