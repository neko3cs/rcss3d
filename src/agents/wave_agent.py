#!/usr/bin/env python3
"""Minimal RoboCup 3D Soccer Simulation test agent that waves its arms and turns its head."""

import math
import re
import socket
import struct
import sys

HOST = "127.0.0.1"
PORT = 3100
TEAM_NAME = "WaveDemo"
UNUM = 2

HJ_PATTERN = re.compile(r"\(HJ\s+\(n\s+(\w+)\)\s+\(ax\s+([-0-9.eE]+)\)\)")
TIME_PATTERN = re.compile(r"\(time\s+\(now\s+([-0-9.eE]+)\)\)")


def send_msg(sock: socket.socket, msg: str) -> None:
    payload = msg.encode("ascii")
    sock.sendall(struct.pack("!I", len(payload)) + payload)


def recv_exact(sock: socket.socket, n: int) -> bytes:
    buf = bytearray()
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise ConnectionError("Server closed connection")
        buf.extend(chunk)
    return bytes(buf)


def recv_msg(sock: socket.socket) -> str:
    header = recv_exact(sock, 4)
    (length,) = struct.unpack("!I", header)
    return recv_exact(sock, length).decode("ascii", errors="replace")


def p_control(current: float, target: float, kp: float = 0.12, max_vel: float = 6.0) -> float:
    vel = kp * (target - current)
    return max(-max_vel, min(max_vel, vel))


def main() -> None:
    print(f"Connecting to {HOST}:{PORT} ...", flush=True)
    with socket.create_connection((HOST, PORT), timeout=10.0) as sock:
        sock.settimeout(None)
        send_msg(sock, "(scene rsg/agent/nao/nao.rsg)")
        recv_msg(sock)

        send_msg(sock, f"(init (unum {UNUM})(teamname {TEAM_NAME}))")
        recv_msg(sock)

        send_msg(sock, "(beam -2 0 0)")
        print("Connected and spawned NAO! Waving arms and turning head...", flush=True)

        step = 0
        while True:
            msg = recv_msg(sock)
            joints = {name: float(val) for name, val in HJ_PATTERN.findall(msg)}
            time_match = TIME_PATTERN.search(msg)
            t = float(time_match.group(1)) if time_match else step * 0.02

            # Target angles (degrees): keep legs steady, raise & wave arms, turn head
            targets = {
                "hj1": 45.0 * math.sin(2.0 * t),
                "hj2": 15.0 * math.sin(1.5 * t),
                "laj1": 60.0 + 30.0 * math.sin(3.0 * t),
                "laj2": 45.0 + 25.0 * math.sin(3.0 * t),
                "laj3": 0.0,
                "laj4": -45.0 + 35.0 * math.cos(4.0 * t),
                "raj1": 60.0 - 30.0 * math.sin(3.0 * t),
                "raj2": -45.0 - 25.0 * math.sin(3.0 * t),
                "raj3": 0.0,
                "raj4": 45.0 - 35.0 * math.cos(4.0 * t),
                "llj1": 0.0,
                "llj2": 0.0,
                "llj3": 0.0,
                "llj4": 0.0,
                "llj5": 0.0,
                "llj6": 0.0,
                "rlj1": 0.0,
                "rlj2": 0.0,
                "rlj3": 0.0,
                "rlj4": 0.0,
                "rlj5": 0.0,
                "rlj6": 0.0,
            }

            cmds = []
            for perceptor, target in targets.items():
                effector = perceptor.replace("j", "e", 1)
                current = joints.get(perceptor, 0.0)
                vel = p_control(current, target)
                cmds.append(f"({effector} {vel:.2f})")

            send_msg(sock, "".join(cmds))
            if step == 0:
                print(f"First perception received ({len(joints)} joints, t={t:.2f}s).", flush=True)
            step += 1


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        print("\nStopped.", flush=True)
        sys.exit(0)
