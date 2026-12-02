"""rcssserver3d のエージェントポート (TCP 3100) の軽量クライアント。

Python 側の通信境界。サーバー表現の関節角を **論理座標（内部表現）** へ、論理座標の関節速度をサーバー表現へ変換する
ときに限り、.NET の `Communication/JointSymmetry.cs` と同じ 5 関節（`rlj2`/`rlj6`/`raj2`/`laj3`/`laj4`）の符号を反転する。
これ以外の層（`spec`・`env`・`symmetry`）では反転しない。目標角→速度の P 制御は .NET の `JointController` と同じ式を使う。
"""

from __future__ import annotations

import math
import socket
from dataclasses import dataclass, field
from typing import Mapping

from monitor.framing import FrameDecoder, encode_frame
from monitor.sexp import SExp, parse_all

from .spec import (
    ACTION_GAIN,
    FLIPPED_JOINTS,
    FOOT_NAMES,
    JOINT_LIMITS_DEG,
    JOINT_NAMES,
    MAX_JOINT_VELOCITY,
)

DEFAULT_HOST = "localhost"
DEFAULT_PORT = 3100

_LIMITS = dict(zip(JOINT_NAMES, JOINT_LIMITS_DEG))


def apply_joint_symmetry(joint: str, value: float) -> float:
    """サーバー表現と論理座標を相互変換する（自己逆変換）。通信境界専用。"""
    return -value if joint in FLIPPED_JOINTS else value


def effector_name(joint: str) -> str:
    """知覚器名（`laj1`）→ エフェクタ名（`lae1`）。"""
    return joint.replace("j", "e", 1)


@dataclass
class Sensors:
    """1 フレームのセンサー値（関節角は論理座標の deg）。"""

    time: float | None = None
    joints_deg: dict[str, float] = field(default_factory=dict)
    gyro: tuple[float, float, float] = (0.0, 0.0, 0.0)
    accel: tuple[float, float, float] = (0.0, 0.0, 0.0)
    left_foot: tuple[float, ...] | None = None  # (cx, cy, cz, fx, fy, fz)
    right_foot: tuple[float, ...] | None = None


def _children(node: SExp) -> list[list[SExp]]:
    return [c for c in node[1:] if isinstance(c, list) and c] if isinstance(node, list) else []


def _numbers(node: list[SExp] | None, count: int) -> tuple[float, ...] | None:
    if node is None:
        return None
    try:
        values = tuple(float(v) for v in node[1:] if isinstance(v, str))
    except ValueError:
        return None
    return values if len(values) == count and all(math.isfinite(v) for v in values) else None


def _find(node: SExp, key: str) -> list[SExp] | None:
    return next((c for c in _children(node) if c[0] == key), None)


def parse_sensors(frame: str, previous: Sensors | None = None) -> Sensors:
    """サーバーフレームを `Sensors` へ。関節角は論理座標へ変換する。関節角・ジャイロ・加速度・時刻が無いフレームは前回値を保つ（足圧は保たない）。"""
    sensors = Sensors()
    if previous is not None:
        sensors.joints_deg = dict(previous.joints_deg)
        sensors.gyro, sensors.accel, sensors.time = previous.gyro, previous.accel, previous.time
    for node in parse_all(frame):
        if not isinstance(node, list) or not node:
            continue
        tag = node[0]
        if tag == "time":
            now = _numbers(_find(node, "now"), 1)
            sensors.time = now[0] if now else sensors.time
        elif tag == "HJ":
            name, axis = _find(node, "n"), _numbers(_find(node, "ax"), 1)
            if name and len(name) > 1 and isinstance(name[1], str) and axis is not None:
                sensors.joints_deg[name[1]] = apply_joint_symmetry(name[1], axis[0])
        elif tag == "GYR":
            sensors.gyro = _numbers(_find(node, "rt"), 3) or sensors.gyro
        elif tag == "ACC":
            sensors.accel = _numbers(_find(node, "a"), 3) or sensors.accel
        elif tag == "FRP":
            name = _find(node, "n")
            point, force = _numbers(_find(node, "c"), 3), _numbers(_find(node, "f"), 3)
            if name and len(name) > 1 and point is not None and force is not None:
                if name[1] == FOOT_NAMES[0]:
                    sensors.left_foot = (*point, *force)
                elif name[1] == FOOT_NAMES[1]:
                    sensors.right_foot = (*point, *force)
    return sensors


def joint_velocities(
    targets_deg: Mapping[str, float],
    current_deg: Mapping[str, float],
    gain: float = ACTION_GAIN,
    max_velocity: float = MAX_JOINT_VELOCITY,
) -> dict[str, float]:
    """論理座標の目標角から関節速度（rad/s）を計算する（.NET `JointController` と同じ P 制御）。目標・現在角が無い関節は 0。"""
    velocities: dict[str, float] = {}
    for name in JOINT_NAMES:
        velocity = 0.0
        if name in targets_deg and name in current_deg:
            low, high = _LIMITS[name]
            error = min(high, max(low, targets_deg[name])) - current_deg[name]
            velocity = min(max_velocity, max(-max_velocity, gain * error))
        velocities[name] = velocity if math.isfinite(velocity) else 0.0
    return velocities


def _format_velocity(value: float) -> str:
    """小数 5 桁の固定小数表記（指数表記と `-0` を避ける。.NET `EffectorBuilder` の `0.#####` と同じ）。"""
    text = f"{value:.5f}".rstrip("0").rstrip(".")
    return "0" if text in ("", "-0") else text


def build_effector_message(velocities: Mapping[str, float]) -> str:
    """論理座標の関節速度からエフェクタ S 式を作る（5 関節はここで符号反転）。末尾は必ず `(syn)`。"""
    parts = []
    for name, velocity in velocities.items():
        server_velocity = apply_joint_symmetry(name, velocity) + 0.0  # -0 を 0 にする
        parts.append(f"({effector_name(name)} {_format_velocity(server_velocity)})")
    return "".join(parts) + "(syn)"


class AgentClient:
    """1 体のエージェントとして接続し、1 サイクルずつ `step` する。"""

    def __init__(
        self,
        host: str = DEFAULT_HOST,
        port: int = DEFAULT_PORT,
        team: str = "RL",
        unum: int = 2,
        robot_type: int | None = None,
        timeout: float = 10.0,
    ) -> None:
        self.host, self.port, self.team, self.unum = host, port, team, unum
        self.robot_type = robot_type
        self.timeout = timeout
        self.sensors = Sensors()
        self._sock: socket.socket | None = None
        self._decoder = FrameDecoder()
        self._pending: list[str] = []

    # ---- 接続 -----------------------------------------------------------------
    def connect(self) -> Sensors:
        """接続して scene・init を送り、最初の知覚フレームを返す。"""
        sock = socket.create_connection((self.host, self.port), timeout=self.timeout)
        sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self._sock, self._decoder, self._pending = sock, FrameDecoder(), []
        scene = "(scene rsg/agent/nao/nao.rsg)" if self.robot_type is None else f"(scene rsg/agent/nao/nao_hetero.rsg {self.robot_type})"
        self._send(scene)
        self._receive()
        self._send(f"(init (unum {self.unum})(teamname {self.team}))")
        self.sensors = parse_sensors(self._receive())
        return self.sensors

    def close(self) -> None:
        if self._sock is not None:
            self._sock.close()
            self._sock = None

    def __enter__(self) -> "AgentClient":
        self.connect()
        return self

    def __exit__(self, *exc: object) -> None:
        self.close()

    # ---- 1 サイクル -------------------------------------------------------------
    def step(self, targets_deg: Mapping[str, float]) -> Sensors:
        """目標角（論理座標・deg）から速度指令を送り、次の知覚フレームを返す。"""
        velocities = joint_velocities(targets_deg, self.sensors.joints_deg)
        self._send(build_effector_message(velocities))
        # 足圧は接触が無いフレームでは出力されないため、`parse_sensors` は前回値を持ち越さない。
        self.sensors = parse_sensors(self._receive(), self.sensors)
        return self.sensors

    # ---- 低レベル I/O -----------------------------------------------------------
    def _send(self, text: str) -> None:
        if self._sock is None:
            raise RuntimeError("not connected")
        self._sock.sendall(encode_frame(text))

    def _receive(self) -> str:
        if self._sock is None:
            raise RuntimeError("not connected")
        self._sock.settimeout(self.timeout)
        while not self._pending:
            try:
                data = self._sock.recv(65536)
            except socket.timeout as exc:
                raise TimeoutError("no agent frame received") from exc
            if not data:
                raise ConnectionError("agent connection closed by server")
            self._pending.extend(self._decoder.feed(data))
        return self._pending.pop(0)


__all__ = [
    "AgentClient",
    "Sensors",
    "apply_joint_symmetry",
    "build_effector_message",
    "effector_name",
    "joint_velocities",
    "parse_sensors",
]
