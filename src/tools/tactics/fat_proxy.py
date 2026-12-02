"""軽量ビルトイン FatProxy 中継サーバー。

.NET エージェント（`--fat-proxy`）が送る `(proxy dash <fwd> <side> <turn>)` と `(proxy kick <power> <dir> <elev>)` を解釈し、
rcssserver3d のモニターポートの `(agent ...)` / `(ball ...)` コマンドで選手・ボールを動かす。それ以外のエフェクタ
（`scene` / `init` / `beam` / `say` / `syn`）はエージェントポートへそのまま中継する。

単位（`EffectorBuilder.AddProxyDash` / `AddProxyKick` と一致）:
- dash: 前後・左右は最大速度に対する百分率 [-100, 100]（前・左が正）、旋回は胴体基準の目標方向 deg [-60, 60]。
- kick: 強さ [0, 10]、方向は胴体基準の水平角 deg（反時計回りが正）、仰角 [0, 70] deg。
エージェントは自チーム基準座標（右チームは x・y を反転）で動くため、`compute_kick_velocity` の向きはチーム基準、
`compute_dash_pose` はサーバー絶対座標を扱う。
"""

from __future__ import annotations

import math
import re
import socket
import threading
from dataclasses import dataclass
from typing import Callable

from monitor.framing import FrameDecoder, encode_frame

MAX_DASH_PERCENT = 100.0
MAX_KICK_POWER = 10.0
FIELD_HALF_X = 15.0
FIELD_HALF_Y = 10.0
UPRIGHT_Z = 0.385
KICK_RANGE_M = 0.6
KICK_COOLDOWN_S = 0.5  # シミュレーション時間

_NUM = r"([-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)"
_DASH_RE = re.compile(rf"\(proxy\s+dash\s+{_NUM}\s+{_NUM}\s+{_NUM}\s*\)")
_KICK_RE = re.compile(rf"\(proxy\s+kick\s+{_NUM}\s+{_NUM}\s+{_NUM}\s*\)")
_INIT_RE = re.compile(r"\(init\s*\(unum\s+(\d+)\)\s*\(teamname\s+([^\s()]+)\)\s*\)")


@dataclass(frozen=True)
class ProxyDash:
    forward: float  # %（前が正）
    sideways: float  # %（左が正）
    turn_deg: float  # 胴体基準の目標方向


@dataclass(frozen=True)
class ProxyKick:
    power: float  # [0, 10]
    direction_deg: float  # 胴体基準
    elevation_deg: float


def parse_proxy_commands(message: str) -> tuple[ProxyDash | None, ProxyKick | None, str]:
    """メッセージから proxy 指令を取り出し、残りのエフェクタ文字列（サーバー転送用）を返す。複数ある場合は最後を採用。"""
    dash = kick = None
    for m in _DASH_RE.finditer(message):
        dash = ProxyDash(*(float(g) for g in m.groups()))
    for m in _KICK_RE.finditer(message):
        kick = ProxyKick(*(float(g) for g in m.groups()))
    rest = _KICK_RE.sub("", _DASH_RE.sub("", message))
    return dash, kick, rest


def _normalize_deg(deg: float) -> float:
    deg = math.fmod(deg + 180.0, 360.0)
    if deg <= 0.0:
        deg += 360.0
    return deg - 180.0


def compute_dash_pose(
    x: float,
    y: float,
    z: float,
    yaw_deg: float,
    dash: ProxyDash,
    dt: float = 0.02,
    max_speed: float = 0.85,
    max_turn_deg_per_s: float = 120.0,
) -> tuple[float, float, float, float]:
    """現在姿勢（サーバー絶対座標、yaw は反時計回りが正）から 1 ステップ後の `(nx, ny, nz, nyaw_deg)`。"""
    fwd = max(-MAX_DASH_PERCENT, min(MAX_DASH_PERCENT, dash.forward)) / MAX_DASH_PERCENT * max_speed
    side = max(-MAX_DASH_PERCENT, min(MAX_DASH_PERCENT, dash.sideways)) / MAX_DASH_PERCENT * max_speed
    rad = math.radians(yaw_deg)
    dx = (fwd * math.cos(rad) - side * math.sin(rad)) * dt
    dy = (fwd * math.sin(rad) + side * math.cos(rad)) * dt
    max_step = max_turn_deg_per_s * dt
    nyaw = _normalize_deg(yaw_deg + max(-max_step, min(max_step, dash.turn_deg)))
    nx = max(-FIELD_HALF_X, min(FIELD_HALF_X, x + dx))
    ny = max(-FIELD_HALF_Y, min(FIELD_HALF_Y, y + dy))
    return nx, ny, UPRIGHT_Z, nyaw


def compute_kick_velocity(
    kick: ProxyKick, player_yaw_deg: float, is_right_team: bool, max_speed: float = 11.0
) -> tuple[float, float, float]:
    """ボール初速（サーバー絶対座標）。`player_yaw_deg` は選手のチーム基準の向き（右チームは +180° でサーバー座標へ）。"""
    power = max(0.0, min(MAX_KICK_POWER, kick.power))
    elev = math.radians(max(0.0, min(70.0, kick.elevation_deg)))
    heading = math.radians(player_yaw_deg + kick.direction_deg + (180.0 if is_right_team else 0.0))
    speed = power / MAX_KICK_POWER * max_speed
    horizontal = speed * math.cos(elev)
    return horizontal * math.cos(heading), horizontal * math.sin(heading), speed * math.sin(elev)


class _Monitor:  # 型ヒント用の最小インターフェース（MonitorClient 互換）
    def set_agent(self, unum, team, pos, rot=None) -> None: ...
    def set_ball(self, pos, vel=(0.0, 0.0, 0.0)) -> None: ...


@dataclass
class _AgentPose:
    pos: tuple[float, float, float]
    yaw_deg: float  # サーバー絶対
    last_kick_time: float = -math.inf


class FatProxyBridge:
    """エージェント接続ごとに rcssserver3d へ中継し、proxy 指令をモニターコマンドへ変換する。"""

    def __init__(
        self,
        server_host: str = "127.0.0.1",
        server_port: int = 3100,
        monitor: _Monitor | None = None,
        listen_host: str = "127.0.0.1",
        listen_port: int = 0,
        left_team: str = "TacticsLeft",
        right_team: str = "TacticsRight",
        kick_range: float = KICK_RANGE_M,
        kick_cooldown_s: float = KICK_COOLDOWN_S,
    ) -> None:
        self.server_host, self.server_port = server_host, server_port
        self.monitor = monitor
        self.listen_host, self.listen_port = listen_host, listen_port
        self.left_team, self.right_team = left_team, right_team
        self.kick_range, self.kick_cooldown_s = kick_range, kick_cooldown_s
        self.send_lock = threading.RLock()  # モニターへの送信（呼び出し側の送信も同じ鍵で保護する）
        self._state_lock = threading.Lock()
        self._poses: dict[tuple[str, int], _AgentPose] = {}
        self._ball: tuple[float, float, float] | None = None
        self._sim_time = 0.0
        self._stop = threading.Event()
        self._listener: socket.socket | None = None
        self._threads: list[threading.Thread] = []
        self._socks: list[socket.socket] = []
        self._socks_lock = threading.Lock()

    # ---- 状態更新（モニター受信側スレッドから呼ぶ） ---------------------------------
    def update_state(self, agents, ball, sim_time: float | None = None) -> None:
        """`agents`: `AgentState` 列、`ball`: (x, y, z) または None。"""
        with self._state_lock:
            for a in agents:
                prev = self._poses.get((a.team, a.unum))
                # MonitorTracker の yaw_deg は NAO 胴体ローカル +x（右）の向きなので、正面（+y）基準へ +90° 補正する
                field_yaw = _normalize_deg(a.yaw_deg + 90.0)
                self._poses[(a.team, a.unum)] = _AgentPose(
                    tuple(a.pos), field_yaw, prev.last_kick_time if prev else -math.inf
                )
            if ball is not None:
                self._ball = tuple(ball)
            if sim_time is not None:
                self._sim_time = sim_time

    def update_from_tracker(self, tracker) -> None:
        self.update_state(tracker.agents(), tracker.ball_position(), tracker.time)

    # ---- ライフサイクル -------------------------------------------------------------
    @property
    def port(self) -> int:
        if self._listener is None:
            raise RuntimeError("bridge is not started")
        return self._listener.getsockname()[1]

    def start(self) -> "FatProxyBridge":
        listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        listener.bind((self.listen_host, self.listen_port))
        listener.listen(32)
        listener.settimeout(0.2)
        self._listener = listener
        self._spawn(self._accept_loop)
        return self

    def close(self) -> None:
        self._stop.set()
        listener, self._listener = self._listener, None
        if listener is not None:
            listener.close()
        with self._socks_lock:
            socks = list(self._socks)
        for s in socks:
            for op in (lambda s=s: s.shutdown(socket.SHUT_RDWR), s.close):
                try:
                    op()
                except OSError:
                    pass
        for t in self._threads:
            t.join(timeout=2.0)
        self._threads.clear()

    def __enter__(self) -> "FatProxyBridge":
        return self.start()

    def __exit__(self, *exc: object) -> None:
        self.close()

    def _spawn(self, target: Callable[..., None], *args: object) -> None:
        t = threading.Thread(target=target, args=args, daemon=True)
        t.start()
        self._threads.append(t)

    def _track(self, sock: socket.socket) -> None:
        with self._socks_lock:
            self._socks.append(sock)

    # ---- 中継 -----------------------------------------------------------------------
    def _accept_loop(self) -> None:
        listener = self._listener  # close() が self._listener を None にしても動き続けられるよう保持する
        while not self._stop.is_set() and listener is not None:
            try:
                conn, _ = listener.accept()
            except socket.timeout:
                continue
            except OSError:
                return
            try:
                upstream = socket.create_connection((self.server_host, self.server_port), timeout=10.0)
            except OSError:
                conn.close()
                continue
            upstream.settimeout(None)
            for s in (conn, upstream):
                s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                self._track(s)
            self._spawn(self._agent_to_server, conn, upstream)
            self._spawn(self._server_to_agent, upstream, conn)

    def _server_to_agent(self, upstream: socket.socket, conn: socket.socket) -> None:
        try:
            while not self._stop.is_set():
                data = upstream.recv(65536)
                if not data:
                    break
                conn.sendall(data)
        except OSError:
            pass
        finally:
            self._close_pair(conn, upstream)

    def _agent_to_server(self, conn: socket.socket, upstream: socket.socket) -> None:
        decoder = FrameDecoder()
        identity: tuple[str, int] | None = None
        try:
            while not self._stop.is_set():
                data = conn.recv(65536)
                if not data:
                    break
                for message in decoder.feed(data):
                    if identity is None and (m := _INIT_RE.search(message)):
                        identity = (self._side_of(m.group(2)), int(m.group(1)))
                    dash, kick, rest = parse_proxy_commands(message)
                    if identity is not None:
                        if dash is not None:
                            self._apply_dash(identity, dash)
                        if kick is not None:
                            self._apply_kick(identity, kick)
                    if rest.strip():
                        upstream.sendall(encode_frame(rest))
        except (OSError, ValueError):
            pass
        finally:
            self._close_pair(conn, upstream)

    @staticmethod
    def _close_pair(*socks: socket.socket) -> None:
        for s in socks:
            try:
                s.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            s.close()

    def _side_of(self, team_name: str) -> str:
        return "Right" if team_name == self.right_team and team_name != self.left_team else "Left"

    # ---- proxy 指令の適用 -----------------------------------------------------------
    def _apply_dash(self, identity: tuple[str, int], dash: ProxyDash) -> None:
        if abs(dash.forward) < 1e-3 and abs(dash.sideways) < 1e-3 and abs(dash.turn_deg) < 1e-3:
            return
        with self._state_lock:
            pose = self._poses.get(identity)
            if pose is None or self.monitor is None:
                return
            nx, ny, nz, nyaw = compute_dash_pose(*pose.pos, pose.yaw_deg, dash)
            pose.pos, pose.yaw_deg = (nx, ny, nz), nyaw  # 次のモニター更新までは自分の計算結果を起点にする
        side, unum = identity
        # rcssserver3d の (move x y z rot) は MonitorTracker.yaw_deg と同じ胴体 +x 基準（field_yaw - 90°）
        with self.send_lock:
            self.monitor.set_agent(unum, side, (nx, ny, nz), _normalize_deg(nyaw - 90.0))

    def _apply_kick(self, identity: tuple[str, int], kick: ProxyKick) -> None:
        with self._state_lock:
            pose, ball = self._poses.get(identity), self._ball
            if pose is None or ball is None or self.monitor is None:
                return
            if math.hypot(ball[0] - pose.pos[0], ball[1] - pose.pos[1]) > self.kick_range:
                return
            if self._sim_time - pose.last_kick_time < self.kick_cooldown_s:
                return
            pose.last_kick_time = self._sim_time
            is_right = identity[0] == "Right"
            yaw_team = pose.yaw_deg - (180.0 if is_right else 0.0)
            vel = compute_kick_velocity(kick, yaw_team, is_right)
        with self.send_lock:
            self.monitor.set_ball(ball, vel)
