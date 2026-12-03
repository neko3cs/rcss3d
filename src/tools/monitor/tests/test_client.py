import socket
import threading

import pytest

from monitor import MonitorClient
from monitor.client import field_yaw_to_move_rot
from monitor.framing import FrameDecoder, encode_frame


class FakeMonitorServer:
    """1 接続だけ受け付け、受信フレームを記録し、指定メッセージを送る簡易サーバー。"""

    def __init__(self, to_send):
        self.received: list[str] = []
        self._to_send = to_send
        self._listener = socket.socket()
        self._listener.bind(("127.0.0.1", 0))
        self._listener.listen(1)
        self.port = self._listener.getsockname()[1]
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()

    def _run(self):
        conn, _ = self._listener.accept()
        with conn:
            data = b"".join(encode_frame(m) for m in self._to_send)
            for i in range(0, len(data), 5):  # 細切れで送ってフレーム再構成を確認
                conn.sendall(data[i : i + 5])
            decoder = FrameDecoder()
            conn.settimeout(2)
            try:
                while len(self.received) < 3:
                    chunk = conn.recv(4096)
                    if not chunk:
                        break
                    self.received += decoder.feed(chunk)
            except OSError:
                pass
        self._listener.close()

    def join(self):
        self._thread.join(timeout=3)


def test_client_receives_state_and_sends_commands():
    server = FakeMonitorServer(
        [
            "((play_modes BeforeKickOff PlayOn)(time 0)(play_mode 0))(RSG 0 1)"
            "((nd TRF (SLT 1 0 0 0 0 1 0 0 0 0 1 0 1 2 3 1)(nd StaticMesh (load models/soccerball.obj))))",
            "((time 0.02)(play_mode 1))",
        ]
    )
    with MonitorClient("127.0.0.1", server.port, timeout=2) as client:
        client.wait_for_scene(timeout=2)
        client.wait_until(lambda t: t.play_mode == "PlayOn", timeout=2)
        assert client.tracker.time == 0.02
        assert client.tracker.ball_position() == pytest.approx((1, 2, 3))
        client.set_play_mode("PlayOn")
        client.set_ball((0, 0, 0.042), (1, 0, 0))
        client.set_agent(1, "Left", (-2, 0, 0.4), rot=0)
        server.join()
    assert server.received == [
        "(playMode PlayOn)",
        "(ball (pos 0 0 0.042) (vel 1 0 0))",
        "(agent (unum 1) (team Left) (move -2 0 0.4 -90))",  # フィールド 0°（+x）→ (move) は -90
    ]


@pytest.mark.parametrize(
    ("field_yaw", "move_rot"),
    [(0, -90), (90, 0), (180, 90), (-90, 180), (270, 180), (-180, 90), (45, -45), (360, -90)],
)
def test_field_yaw_to_move_rot_subtracts_90_and_normalizes(field_yaw, move_rot):
    assert field_yaw_to_move_rot(field_yaw) == pytest.approx(move_rot)
    assert -180.0 < field_yaw_to_move_rot(field_yaw) <= 180.0


class RecordingClient(MonitorClient):
    def __init__(self):
        super().__init__()
        self.sent: list[str] = []

    def send(self, text):
        self.sent.append(text)


def test_set_agent_takes_field_heading_and_sends_move_rot():
    client = RecordingClient()
    for rot in (0.0, 90.0, 180.0, -90.0):
        client.set_agent(2, "Right", (1, 0, 0.4), rot=rot)
    client.set_agent(2, "Right", (1, 0, 0.4))
    assert client.sent == [
        "(agent (unum 2) (team Right) (move 1 0 0.4 -90))",
        "(agent (unum 2) (team Right) (move 1 0 0.4 0))",
        "(agent (unum 2) (team Right) (move 1 0 0.4 90))",
        "(agent (unum 2) (team Right) (move 1 0 0.4 180))",
        "(agent (unum 2) (team Right) (pos 1 0 0.4))",
    ]
    with pytest.raises(ValueError):
        client.set_agent(2, "Right", (1, 0, 0.4), rot=float("nan"))


def test_client_timeout_and_close_detection():
    server = FakeMonitorServer([])
    with MonitorClient("127.0.0.1", server.port, timeout=0.2) as client:
        with pytest.raises(TimeoutError):
            client.poll()
    server.join()


def test_wait_until_returns_immediately_when_already_satisfied():
    server = FakeMonitorServer([])  # 何も送らない: 受信待ちすれば TimeoutError になる
    with MonitorClient("127.0.0.1", server.port, timeout=0.2) as client:
        assert client.wait_until(lambda t: True, timeout=0.2) is client.tracker
    server.join()


def test_send_and_read_before_connect_raise_runtime_error():
    client = MonitorClient("127.0.0.1", 1)
    with pytest.raises(RuntimeError, match="not connected"):
        client.send("(x)")
    with pytest.raises(RuntimeError, match="not connected"):
        client.read_message()


def test_reconnect_resets_decoder_pending_and_tracker():
    first = FakeMonitorServer(["((time 5))"])
    client = MonitorClient("127.0.0.1", first.port, timeout=2)
    client.connect()
    client.poll(2)
    assert client.tracker.time == 5.0
    client._decoder.feed(b"\x00\x00\x00\x09(partial")  # 中途半端な受信データ
    client._pending.append("(stale)")
    client.close()
    first.join()

    second = FakeMonitorServer(["((time 1))"])
    client.port = second.port
    client.connect()
    assert client.tracker.time is None and client._pending == []
    client.poll(2)
    assert client.tracker.time == 1.0
    client.close()
    second.join()


def test_drain_consumes_all_buffered_messages_without_blocking():
    server = FakeMonitorServer(["((time 0.04))", "((time 0.08))", "((time 0.12))"])
    with MonitorClient("127.0.0.1", server.port, timeout=2) as client:
        client.wait_until(lambda t: t.time is not None, timeout=2)
        # 残りのフレームをすべて読み切るまで待ってから drain の非ブロッキング挙動も確認する
        client.wait_until(lambda t: t.time == 0.12, timeout=2)
        assert client.drain().time == 0.12  # 追加フレームが無くてもブロックしない
    server.join()

    # すでに _pending に積まれた複数フレームを 1 回の drain で最新まで反映する
    server2 = FakeMonitorServer(["((time 1.0))", "((time 2.0))"])
    with MonitorClient("127.0.0.1", server2.port, timeout=2) as client:
        client._pending.extend(["((time 0.5))", "((time 0.75))"])
        assert client.drain().time >= 0.75
    server2.join()
