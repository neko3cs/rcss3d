"""rcssserver3d モニターポート (TCP 3200) クライアント。"""

from __future__ import annotations

import math
import select
import socket
import time
from typing import Callable, Iterable

from .commands import agent_command, ball_command, play_mode_command, time_command
from .framing import FrameDecoder, encode_frame
from .tracker import MonitorTracker

DEFAULT_HOST = "localhost"
DEFAULT_PORT = 3200


def field_yaw_to_move_rot(field_yaw_deg: float) -> float:
    """フィールド向き（0° = +x）を rcssserver3d `(move x y z deg)` の deg（= field_yaw - 90°）へ変換し (-180, 180] に正規化する。

    非有限値はそのまま返し、`agent_command` 側の検証で弾かせる。
    """
    if not math.isfinite(field_yaw_deg):
        return field_yaw_deg
    deg = (field_yaw_deg - 90.0) % 360.0
    return deg - 360.0 if deg > 180.0 else deg


class MonitorClient:
    """接続・コマンド送信・メッセージ受信を行い、`tracker` に最新状態を反映する。"""

    def __init__(self, host: str = DEFAULT_HOST, port: int = DEFAULT_PORT, timeout: float = 10.0) -> None:
        self.host = host
        self.port = port
        self.timeout = timeout
        self.tracker = MonitorTracker()
        self._sock: socket.socket | None = None
        self._decoder = FrameDecoder()
        self._pending: list[str] = []

    # ---- 接続 -----------------------------------------------------------------
    def connect(self) -> "MonitorClient":
        sock = socket.create_connection((self.host, self.port), timeout=self.timeout)
        sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self._sock = sock
        self._decoder = FrameDecoder()
        self._pending.clear()
        self.tracker = MonitorTracker()
        return self

    def close(self) -> None:
        if self._sock is not None:
            self._sock.close()
            self._sock = None

    def __enter__(self) -> "MonitorClient":
        return self.connect()

    def __exit__(self, *exc: object) -> None:
        self.close()

    # ---- 送信 -----------------------------------------------------------------
    def send(self, text: str) -> None:
        if self._sock is None:
            raise RuntimeError("not connected")
        self._sock.sendall(encode_frame(text))

    def set_ball(self, pos: Iterable[float], vel: Iterable[float] = (0.0, 0.0, 0.0)) -> None:
        self.send(ball_command(pos, vel))

    def set_agent(self, unum: int, team: str, pos: Iterable[float], rot: float | None = None) -> None:
        """`rot` はフィールド向き（0° = +x、反時計回り正。`AgentState.yaw_deg` と同じ基準）。"""
        self.send(agent_command(unum, team, pos, None if rot is None else field_yaw_to_move_rot(rot)))

    def set_play_mode(self, mode: str) -> None:
        self.send(play_mode_command(mode))

    def set_time(self, seconds: float = 0.0) -> None:
        """ゲーム時刻を書き換える。高速モードのサーバーは累積時刻が `RuleHalfTime` に達すると時刻が止まる（実測）ため、
        エピソード開始時に 0 へ戻す。"""
        self.send(time_command(seconds))

    # ---- 受信 -----------------------------------------------------------------
    def read_message(self, timeout: float | None = None) -> str:
        """次のメッセージ文字列を 1 つ返す。タイムアウト時は TimeoutError。"""
        if self._sock is None:
            raise RuntimeError("not connected")
        self._sock.settimeout(self.timeout if timeout is None else timeout)
        while not self._pending:
            try:
                data = self._sock.recv(65536)
            except socket.timeout as exc:
                raise TimeoutError("no monitor message received") from exc
            if not data:
                raise ConnectionError("monitor connection closed by server")
            self._pending.extend(self._decoder.feed(data))
        return self._pending.pop(0)

    def poll(self, timeout: float | None = None) -> MonitorTracker:
        """1 メッセージ受信して状態へ反映し、`tracker` を返す。"""
        self.tracker.feed(self.read_message(timeout))
        return self.tracker

    def drain(self) -> MonitorTracker:
        """すでに受信バッファへ届いている全メッセージをブロックせず取り込み、`tracker` を返す。"""
        if self._sock is None:
            raise RuntimeError("not connected")
        while self._pending:
            self.tracker.feed(self._pending.pop(0))
        while True:
            readable, _, _ = select.select([self._sock], [], [], 0.0)
            if not readable:
                break
            data = self._sock.recv(65536)
            if not data:
                raise ConnectionError("monitor connection closed by server")
            self._pending.extend(self._decoder.feed(data))
            while self._pending:
                self.tracker.feed(self._pending.pop(0))
        return self.tracker

    def wait_until(self, predicate: Callable[[MonitorTracker], bool], timeout: float = 10.0) -> MonitorTracker:
        """条件を満たすまで受信し続ける。`timeout` は実時間（秒）。"""
        deadline = time.monotonic() + timeout
        while True:
            if predicate(self.tracker):
                return self.tracker
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError("condition not met before timeout")
            self.poll(min(remaining, self.timeout))

    def wait_for_scene(self, timeout: float = 10.0) -> MonitorTracker:
        """初回 RSG を受信してシーングラフが使える状態になるまで待つ。"""
        return self.wait_until(lambda t: t.has_scene, timeout)
