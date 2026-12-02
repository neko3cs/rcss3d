"""モニターポート 3200 の疎通確認。

接続 → ボール・選手リセット → PlayOn 遷移 → 数秒間の状態取得を行い、結果を標準出力へ表示する。
時刻が進み、PlayOn になり、ボール座標が取得できれば終了コード 0。

    uv run --project src/tools python src/tools/monitor/monitor_smoke.py --duration 5
"""

from __future__ import annotations

import argparse
from pathlib import Path
import sys
import time

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from monitor import MonitorClient, MonitorTracker


def _fmt(pos: tuple[float, float, float] | None) -> str:
    return "n/a" if pos is None else "(%.2f, %.2f, %.2f)" % pos


def describe(t: MonitorTracker) -> str:
    agents = " ".join(
        f"{a.team[0]}{a.unum}@({a.pos[0]:.2f},{a.pos[1]:.2f},{a.pos[2]:.2f})/{a.yaw_deg:.0f}deg"
        for a in t.agents()
    )
    return (
        f"t={t.time if t.time is not None else float('nan'):7.2f} mode={t.play_mode} "
        f"score={t.score_left}-{t.score_right} ball={_fmt(t.ball_position())} agents=[{agents or '-'}]"
    )


def pump(client: MonitorClient, seconds: float) -> None:
    """実時間で `seconds` の間受信し続ける。"""
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            client.poll(timeout=max(deadline - time.monotonic(), 0.01))
        except TimeoutError:
            break


def reset_episode(client: MonitorClient, ball_vel: tuple[float, float, float]) -> None:
    # BeforeKickOff 中はルール側がボールを中央へ戻すため、配置は PlayOn に遷移してから行う
    client.set_play_mode("BeforeKickOff")
    pump(client, 0.5)
    print("kickoff ", describe(client.tracker))
    client.set_play_mode("PlayOn")
    client.set_ball((2.0, 1.0, 0.042), ball_vel)
    for a in client.tracker.agents():
        sign = -1.0 if a.team == "Left" else 1.0
        client.set_agent(a.unum, a.team, (sign * (1.5 + 0.5 * a.unum), 0.0, 0.4), rot=0.0 if sign < 0 else 180.0)
    pump(client, 0.3)
    print("reset   ", describe(client.tracker))


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--host", default="localhost")
    p.add_argument("--port", type=int, default=3200)
    p.add_argument("--duration", type=float, default=5.0, help="PlayOn 後の観測時間（実時間・秒）")
    p.add_argument("--interval", type=float, default=1.0, help="表示間隔（シミュレーション時間・秒）")
    p.add_argument("--ball-vel", type=float, nargs=3, default=(0.0, 0.0, 0.0), metavar=("VX", "VY", "VZ"))
    args = p.parse_args()

    with MonitorClient(args.host, args.port) as client:
        t = client.wait_for_scene()
        print("connected", describe(t))
        pump(client, 0.5)
        reset_episode(client, tuple(args.ball_vel))

        start_wall = time.monotonic()
        start_sim = next_print = client.tracker.time or 0.0
        while time.monotonic() - start_wall < args.duration:
            try:
                t = client.poll(timeout=2.0)
            except TimeoutError:
                print("(no message for 2s: server may be waiting for agents in sync mode)")
                break
            if t.time is not None and t.time >= next_print:
                print("observe ", describe(t))
                next_print = t.time + args.interval

        t = client.tracker
        wall = time.monotonic() - start_wall
        sim = (t.time or 0.0) - start_sim
        print(f"sim advanced {sim:.2f}s in {wall:.2f}s wall (x{sim / wall if wall else 0:.1f})")
        checks = {
            "time advanced": sim > 0,
            "play mode is PlayOn": t.play_mode == "PlayOn",
            "ball position known": t.ball_position() is not None,
        }
        for name, ok in checks.items():
            print(f"{'OK' if ok else 'NG'}: {name}")
        return 0 if all(checks.values()) else 1


if __name__ == "__main__":
    sys.exit(main())
