"""エージェントポートのクライアント: センサー解析・JointSymmetry 境界変換・速度指令・ハンドシェイク。"""

import socket
import threading

import pytest

from monitor.framing import FrameDecoder, encode_frame
from rl import spec
from rl.agent_client import (
    AgentClient,
    apply_joint_symmetry,
    build_effector_message,
    effector_name,
    joint_velocities,
    parse_sensors,
)

FLIPPED = ["rlj2", "rlj6", "raj2", "laj3", "laj4"]

FRAME = (
    "(time (now 1.5))(GS (t 0) (pm PlayOn))"
    "(HJ (n hj1) (ax 10.0))(HJ (n rlj2) (ax 5.0))(HJ (n llj2) (ax 5.0))(HJ (n laj3) (ax -7.0))"
    "(GYR (n torso) (rt 1 2 3))(ACC (n torso) (a 0.1 0.2 9.8))"
    "(FRP (n lf) (c 0.01 0.02 0.03) (f 1 2 3))(FRP (n rf) (c -0.01 0.0 0.0) (f 0 0 4))"
)


def test_symmetry_flips_exactly_the_five_joints_and_is_self_inverse():
    for name in spec.JOINT_NAMES:
        expected = -3.0 if name in FLIPPED else 3.0
        assert apply_joint_symmetry(name, 3.0) == expected
        assert apply_joint_symmetry(name, apply_joint_symmetry(name, 3.0)) == 3.0
    assert set(spec.FLIPPED_JOINTS) == set(FLIPPED)


def test_effector_names():
    assert [effector_name(n) for n in ("hj1", "laj1", "raj4", "llj6", "rlj2")] == ["he1", "lae1", "rae4", "lle6", "rle2"]


def test_parse_sensors_converts_joints_to_logical_coordinates():
    s = parse_sensors(FRAME)
    assert s.time == 1.5
    assert s.joints_deg["hj1"] == 10.0 and s.joints_deg["llj2"] == 5.0
    assert s.joints_deg["rlj2"] == -5.0 and s.joints_deg["laj3"] == 7.0  # サーバー表現 → 論理座標で反転
    assert s.gyro == (1.0, 2.0, 3.0) and s.accel == (0.1, 0.2, 9.8)
    assert s.left_foot == (0.01, 0.02, 0.03, 1.0, 2.0, 3.0) and s.right_foot == (-0.01, 0.0, 0.0, 0.0, 0.0, 4.0)


def test_parse_sensors_keeps_imu_but_not_stale_feet_and_ignores_nan():
    first = parse_sensors(FRAME)
    second = parse_sensors("(time (now 1.52))(HJ (n hj1) (ax nan))(FRP (n lf) (c 0 0 nan) (f 0 0 0))", first)
    assert second.gyro == first.gyro and second.accel == first.accel
    assert second.left_foot is None and second.right_foot is None  # 接触なし・不正 → 足圧なし
    assert second.joints_deg["hj1"] == 10.0  # nan は無視して前回値を保つ


def test_joint_velocities_use_p_control_with_limits_and_ignore_unknown_joints():
    current = {"llj3": 0.0, "rlj3": 0.0, "hj1": 0.0}
    v = joint_velocities({"llj3": 10.0, "rlj3": 1000.0, "hj1": 5.0, "laj1": 3.0}, current, gain=0.4, max_velocity=6.0)
    assert v["llj3"] == pytest.approx(4.0)
    assert v["rlj3"] == pytest.approx(6.0)  # 目標は可動範囲 100 にクランプ → 40 → 速度上限 6
    assert v["laj1"] == 0.0  # 現在角なし
    assert v["rlj1"] == 0.0 and set(v) == set(spec.JOINT_NAMES)


def test_effector_message_inverts_only_flipped_joints_at_the_boundary_and_ends_with_syn():
    message = build_effector_message({name: 1.5 for name in spec.JOINT_NAMES})
    assert message.endswith("(syn)")
    for name in spec.JOINT_NAMES:
        expected = "-1.5" if name in FLIPPED else "1.5"
        assert f"({effector_name(name)} {expected})" in message
    assert "-0" not in build_effector_message({"llj1": -0.0})
    assert build_effector_message({"llj1": 1e-5}) == "(lle1 0.00001)(syn)"
    assert build_effector_message({"llj1": 1e-7}) == "(lle1 0)(syn)"


class FakeAgentServer:
    """scene → init の後に知覚フレームを順に返し、各クライアント送信を記録する。"""

    def __init__(self, frames):
        self.received = []
        self._frames = frames
        self._listener = socket.socket()
        self._listener.bind(("127.0.0.1", 0))
        self._listener.listen(1)
        self.port = self._listener.getsockname()[1]
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()

    @staticmethod
    def _read(conn, decoder):
        while True:
            chunk = conn.recv(4096)
            if not chunk:
                raise ConnectionError
            messages = decoder.feed(chunk)
            if messages:
                return messages[0]

    def _run(self):
        conn, _ = self._listener.accept()
        decoder = FrameDecoder()
        conn.settimeout(3)
        with conn:
            try:
                self.received.append(self._read(conn, decoder))  # scene
                conn.sendall(encode_frame("(time (now 0))"))
                self.received.append(self._read(conn, decoder))  # init
                for frame in self._frames:
                    conn.sendall(encode_frame(frame))
                    self.received.append(self._read(conn, decoder))
            except (OSError, ConnectionError):
                pass
        self._listener.close()

    def join(self):
        self._thread.join(timeout=3)


def test_client_handshake_and_step_against_fake_server():
    server = FakeAgentServer([FRAME, "(time (now 1.52))(HJ (n llj3) (ax 2.0))"])
    with AgentClient("127.0.0.1", server.port, team="T", unum=5, timeout=2) as client:
        assert client.sensors.time == 1.5
        sensors = client.step({"llj3": 12.0, "rlj2": 10.0})
        assert sensors.time == 1.52 and sensors.joints_deg["llj3"] == 2.0
        assert sensors.joints_deg["rlj2"] == -5.0  # 前回値を保持
    server.join()
    assert server.received[0] == "(scene rsg/agent/nao/nao.rsg)"
    assert server.received[1] == "(init (unum 5)(teamname T))"
    command = server.received[2]  # FRAME への返答（FRAME のセンサー値から計算）
    assert command.startswith("(he1 0)") and command.endswith("(syn)")
    # rlj2: 目標 10, 現在（論理座標）-5 → 論理速度 +6（上限）→ サーバー表現は符号反転して -6
    assert "(rle2 -6)" in command
    # llj3 は現在角が未受信なので 0
    assert "(lle3 0)" in command
