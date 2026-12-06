"""モニターポートへ送る制御コマンド（S 式）の生成。"""

from __future__ import annotations

import math
from typing import Iterable

TEAMS = ("Left", "Right")


def _num(value: float) -> str:
    number = float(value)
    if not math.isfinite(number):
        raise ValueError(f"value must be finite, got {value!r}")
    return format(number, ".10g")


def _vec(values: Iterable[float], size: int, name: str) -> str:
    items = list(values)
    if len(items) != size:
        raise ValueError(f"{name} must have {size} components, got {len(items)}")
    return " ".join(_num(v) for v in items)


def ball_command(pos: Iterable[float], vel: Iterable[float] = (0.0, 0.0, 0.0)) -> str:
    """`(ball (pos x y z) (vel vx vy vz))`"""
    return f"(ball (pos {_vec(pos, 3, 'pos')}) (vel {_vec(vel, 3, 'vel')}))"


def agent_command(unum: int, team: str, pos: Iterable[float], rot: float | None = None) -> str:
    """選手配置コマンド。

    `rot` 省略時は `(agent (unum n) (team Left|Right) (pos x y z))`。
    実機（rcssserver3d 0.7.2）では `(rot deg)` は無視され、向きを指定できるのは
    `(move x y z deg)` 形式のみのため、`rot` 指定時はそちらを送る（deg は絶対角、反時計回りが正）。
    `rot` はサーバー生の値で、`(move)` の deg は `field_yaw - 90°`（-90 で +x 向き、0 で +y 向き）。
    フィールド向き（0° = +x）で扱う場合は `MonitorClient.set_agent` を使う。
    """
    if team not in TEAMS:
        raise ValueError(f"team must be one of {TEAMS}, got {team!r}")
    if int(unum) < 1:
        raise ValueError(f"unum must be >= 1, got {unum}")
    place = f"(pos {_vec(pos, 3, 'pos')})"
    if rot is not None:
        place = f"(move {_vec(pos, 3, 'pos')} {_num(rot)})"
    return f"(agent (unum {int(unum)}) (team {team}) {place})"


def play_mode_command(mode: str) -> str:
    """`(playMode <mode>)`。モード名は `play_modes` ヘッダの名称（PlayOn, BeforeKickOff 等）。"""
    if not mode or any(c in mode for c in "() \t\r\n"):
        raise ValueError(f"invalid play mode: {mode!r}")
    return f"(playMode {mode})"


def time_command(seconds: float) -> str:
    """`(time <秒>)`。ゲーム時刻を指定値へ書き換える（長時間稼働で時刻が上限に達して止まったサーバーの復旧用）。"""
    value = float(seconds)
    if not math.isfinite(value) or value < 0:
        raise ValueError(f"time must be a non-negative finite number, got {seconds!r}")
    return f"(time {_num(value)})"
