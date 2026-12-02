import math
import socket
import threading
import time

import pytest

from monitor.framing import FrameDecoder, encode_frame
from monitor.tracker import AgentState
from tactics.fat_proxy import (UPRIGHT_Z, FatProxyBridge, ProxyDash, ProxyKick, compute_dash_pose, compute_kick_velocity,
                               parse_proxy_commands)


def test_parse_dash_and_keep_rest():
    dash, kick, rest = parse_proxy_commands("(proxy dash 100 -50.5 30)(beam -2 0 0)(say hi)(syn)")
    assert dash == ProxyDash(100.0, -50.5, 30.0) and kick is None
    assert rest == "(beam -2 0 0)(say hi)(syn)"


def test_parse_kick_and_both():
    dash, kick, rest = parse_proxy_commands("(proxy dash 0 0 0)(proxy kick 10 -12.5 20)(syn)")
    assert dash == ProxyDash(0, 0, 0) and kick == ProxyKick(10.0, -12.5, 20.0) and rest == "(syn)"


def test_parse_no_proxy():
    msg = "(scene rsg/agent/nao/nao_hetero.rsg 0)(init (unum 1)(teamname A))(syn)"
    assert parse_proxy_commands(msg) == (None, None, msg)


def test_dash_forward_side_turn():
    nx, ny, nz, nyaw = compute_dash_pose(0, 0, 0.3, 0.0, ProxyDash(100, 0, 0))
    assert (nx, ny, nz, nyaw) == pytest.approx((0.85 * 0.02, 0.0, UPRIGHT_Z, 0.0))
    nx, ny, _, _ = compute_dash_pose(0, 0, 0.3, 90.0, ProxyDash(100, 0, 0))  # 前進は向きに従う
    assert (nx, ny) == pytest.approx((0.0, 0.017), abs=1e-9)
    nx, ny, _, _ = compute_dash_pose(0, 0, 0.3, 0.0, ProxyDash(0, 100, 0))  # 左が +y
    assert (nx, ny) == pytest.approx((0.0, 0.017))
    _, _, _, nyaw = compute_dash_pose(0, 0, 0.3, 0.0, ProxyDash(0, 0, 60))  # 旋回は 120deg/s を超えない
    assert nyaw == pytest.approx(2.4)
    _, _, _, nyaw = compute_dash_pose(0, 0, 0.3, 179.0, ProxyDash(0, 0, 60))
    assert -180.0 < nyaw < 0.0


def test_dash_clamped_to_field():
    nx, ny, _, _ = compute_dash_pose(15.0, 10.0, 0.35, 45.0, ProxyDash(100, 0, 0))
    assert (nx, ny) == (15.0, 10.0)


def test_kick_velocity_left_and_right():
    v = compute_kick_velocity(ProxyKick(10.0, 0.0, 0.0), 0.0, False)
    assert v == pytest.approx((11.0, 0.0, 0.0))
    v = compute_kick_velocity(ProxyKick(10.0, 0.0, 0.0), 0.0, True)  # 右チームの前方はサーバー -x
    assert v == pytest.approx((-11.0, 0.0, 0.0), abs=1e-9)
    v = compute_kick_velocity(ProxyKick(5.0, 90.0, 0.0), 0.0, False)  # 胴体基準 +90° は左（+y）
    assert v == pytest.approx((0.0, 5.5, 0.0), abs=1e-9)
    v = compute_kick_velocity(ProxyKick(10.0, 0.0, 30.0), 0.0, False)
    assert v[2] == pytest.approx(11.0 * math.sin(math.radians(30)))
    assert math.sqrt(sum(c * c for c in v)) == pytest.approx(11.0)
    assert compute_kick_velocity(ProxyKick(99.0, 0.0, 0.0), 0.0, False)[0] == pytest.approx(11.0)  # 強さは 10 でクランプ


class FakeMonitor:
    def __init__(self):
        self.agents, self.balls = [], []
        self.event = threading.Event()

    def set_agent(self, unum, team, pos, rot=None):
        self.agents.append((unum, team, pos, rot))
        self.event.set()

    def set_ball(self, pos, vel=(0, 0, 0)):
        self.balls.append((pos, vel))
        self.event.set()


class FakeServer:
    """エージェントポートの代役。受信フレームを記録し、接続直後に 1 フレーム送る。"""

    def __init__(self):
        self.received: list[str] = []
        self._l = socket.socket()
        self._l.bind(("127.0.0.1", 0))
        self._l.listen(1)
        self.port = self._l.getsockname()[1]
        threading.Thread(target=self._run, daemon=True).start()

    def _run(self):
        conn, _ = self._l.accept()
        with conn:
            conn.sendall(encode_frame("hello-from-server"))
            dec = FrameDecoder()
            conn.settimeout(3)
            try:
                while True:
                    chunk = conn.recv(4096)
                    if not chunk:
                        break
                    self.received += dec.feed(chunk)
            except OSError:
                pass
        self._l.close()


def _recv_frame(sock):
    sock.settimeout(3)
    dec = FrameDecoder()
    while True:
        msgs = dec.feed(sock.recv(4096))
        if msgs:
            return msgs[0]


def _wait(cond, timeout=3.0):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if cond():
            return True
        time.sleep(0.01)
    return False


def test_bridge_relays_and_converts_proxy_commands():
    server, monitor = FakeServer(), FakeMonitor()
    with FatProxyBridge("127.0.0.1", server.port, monitor, left_team="L", right_team="R") as bridge:
        # MonitorTracker の yaw_deg = -90° がフィールド +x 向き（正面 0°）
        bridge.update_state([AgentState("Left", 2, (0.0, 0.0, 0.3), -90.0)], (0.3, 0.0, 0.042), 1.0)
        port = bridge.port
        agent = socket.create_connection(("127.0.0.1", port), timeout=3)
        assert _recv_frame(agent) == "hello-from-server"  # サーバー → エージェント
        agent.sendall(encode_frame("(scene rsg/agent/nao/nao.rsg 0)(syn)"))
        agent.sendall(encode_frame("(init (unum 2)(teamname L))(syn)"))
        agent.sendall(encode_frame("(proxy dash 100 0 0)(beam -2 0 0)(syn)"))
        assert _wait(lambda: len(server.received) == 3)
        assert server.received[2] == "(beam -2 0 0)(syn)"  # proxy は除去され、残りが転送される
        assert monitor.event.wait(3)
        unum, team, pos, rot = monitor.agents[0]
        assert (unum, team) == (2, "Left") and pos[0] == pytest.approx(0.017) and rot == pytest.approx(-90.0)
        agent.sendall(encode_frame("(proxy kick 10 0 0)(syn)"))
        assert _wait(lambda: monitor.balls)
        assert monitor.balls[0][1][0] == pytest.approx(11.0)
        agent.sendall(encode_frame("(proxy kick 10 0 0)(syn)"))  # クールダウン中は無視される
        time.sleep(0.2)
        assert len(monitor.balls) == 1
        agent.close()
    assert bridge._threads == []
    bridge.close()  # 2 回目も安全（冪等）
    with pytest.raises(OSError):
        socket.create_connection(("127.0.0.1", port), timeout=0.5)


def test_kick_ignored_when_far_from_ball():
    monitor = FakeMonitor()
    bridge = FatProxyBridge(monitor=monitor)
    # MonitorTracker の yaw_deg = +90° がフィールド -x 向き（正面 180°）
    bridge.update_state([AgentState("Right", 1, (5.0, 0.0, 0.3), 90.0)], (0.0, 0.0, 0.042), 1.0)
    bridge._apply_kick(("Right", 1), ProxyKick(10, 0, 0))
    assert monitor.balls == []
    bridge.update_state([AgentState("Right", 1, (0.3, 0.0, 0.3), 90.0)], (0.0, 0.0, 0.042), 2.0)
    bridge._apply_kick(("Right", 1), ProxyKick(10, 0, 0))  # サーバー正面 180°（-x 向き）= チーム基準の前方
    assert monitor.balls[0][1][0] == pytest.approx(-11.0, abs=1e-9)
