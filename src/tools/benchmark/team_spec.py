"""ベンチマーク対戦チームの起動仕様とプリセット JSON 読み込み。

自作 .NET 11 エージェント（引数・パラメータ JSON・過去コミットビルド）、任意の外部コマンドテンプレート、
および 1 チーム一括起動スクリプト（FCP / UT / Magma 等の外部ベースコード）を統一的に扱える。
"""

from __future__ import annotations

import json
import shlex
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Mapping, Sequence

from cmaes.episodes import default_agent_command

REPO_ROOT = Path(__file__).resolve().parents[3]
TEAM_MODES = ("dotnet", "command", "launch_script")
# rcssserver3d の異種タイプ制約（MaxRobotTypeCount=7, MinRobotTypesCount=3, MaxSumTwoRobotTypes=9）を満たす 11 体配分
DEFAULT_HETERO_TYPES: tuple[int, ...] = (0, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3)
# 少人数チームで前線・中盤・GK が揃う背番号順（11 人時は 1〜11 全員）
PLAYER_UNUM_PRIORITY: tuple[int, ...] = (10, 7, 1, 9, 11, 6, 8, 2, 3, 4, 5)
# プリセット JSON で許可するキー（typo による設定の黙殺を防ぐため未知キーは拒否する）
TEAM_PRESET_KEYS = frozenset({"name", "mode", "agent_cmd", "extra_args", "robot_types", "cwd"})
BENCHMARK_PRESET_KEYS = frozenset(
    {"left", "right", "matches", "players", "half_duration_s", "halves", "swap_sides", "spawn_interval_s"}
)


@dataclass(frozen=True)
class TeamSpec:
    """1 チームの起動定義。"""

    name: str
    mode: str = "dotnet"  # "dotnet" | "command" | "launch_script"
    agent_cmd: tuple[str, ...] | None = None
    extra_args: tuple[str, ...] = ()
    robot_types: tuple[int, ...] | None = None
    cwd: Path | None = None

    def __post_init__(self) -> None:
        if not self.name or any(ch.isspace() or ch in "()" for ch in self.name):
            raise ValueError(f"invalid team name: {self.name!r}")
        if self.mode not in TEAM_MODES:
            raise ValueError(f"mode must be one of {TEAM_MODES}, got {self.mode!r}")
        if self.mode in ("command", "launch_script") and not self.agent_cmd:
            raise ValueError(f"agent_cmd is required when mode={self.mode!r}")
        if self.robot_types is not None:
            if not self.robot_types or any(not (0 <= t <= 4) for t in self.robot_types):
                raise ValueError("robot_types entries must be integers in [0, 4]")

    def robot_type_for(self, unum: int, players_per_team: int) -> int | None:
        """背番号 `unum`（1〜11）の異種ロボットタイプを返す。少人数（<=3）かつ明示指定なしは標準 NAO（None）。"""
        if self.robot_types is not None:
            return self.robot_types[(unum - 1) % len(self.robot_types)]
        if players_per_team >= 4:
            return DEFAULT_HETERO_TYPES[(unum - 1) % len(DEFAULT_HETERO_TYPES)]
        return None

    def build_player_command(
        self,
        *,
        host: str,
        port: int,
        unum: int,
        players_per_team: int,
        team_name: str | None = None,
        repo_root: Path = REPO_ROOT,
    ) -> list[str]:
        """1 体分の起動コマンドを生成する（`mode="launch_script"` では使わない）。"""
        if self.mode == "launch_script":
            raise ValueError("build_player_command is not valid for mode='launch_script'")
        effective_team = team_name or self.name
        robot_type = self.robot_type_for(unum, players_per_team)
        if self.mode == "dotnet":
            base = list(self.agent_cmd) if self.agent_cmd else default_agent_command(repo_root)
            cmd = [
                *base,
                "--host", host,
                "--port", str(port),
                "--team", effective_team,
                "--unum", str(unum),
                "--no-draw",
                "--soccer",
            ]
            if robot_type is not None:
                cmd.extend(["--type", str(robot_type)])
            cmd.extend(self.extra_args)
            return cmd
        # mode == "command": プレースホルダを展開する
        mapping = {
            "host": host,
            "port": str(port),
            "team": effective_team,
            "unum": str(unum),
            "type": str(0 if robot_type is None else robot_type),
        }
        return [token.format(**mapping) for token in (*self.agent_cmd, *self.extra_args)]  # type: ignore[misc]

    def build_launch_script_command(
        self,
        *,
        host: str,
        port: int,
        players_per_team: int,
        team_name: str | None = None,
    ) -> list[str]:
        """`mode="launch_script"` 用の 1 チーム一括起動コマンドを生成する。"""
        if self.mode != "launch_script":
            raise ValueError("build_launch_script_command is only valid for mode='launch_script'")
        mapping = {
            "host": host,
            "port": str(port),
            "team": team_name or self.name,
            "players": str(players_per_team),
        }
        return [token.format(**mapping) for token in (*self.agent_cmd, *self.extra_args)]  # type: ignore[misc]

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "mode": self.mode,
            "agent_cmd": list(self.agent_cmd) if self.agent_cmd is not None else None,
            "extra_args": list(self.extra_args),
            "robot_types": list(self.robot_types) if self.robot_types is not None else None,
            "cwd": str(self.cwd) if self.cwd is not None else None,
        }


def select_unums(players_per_team: int) -> tuple[int, ...]:
    """人数に応じた背番号一覧を返す（11 人の場合は 1〜11 全員）。"""
    if not 1 <= players_per_team <= 11:
        raise ValueError("players_per_team must be between 1 and 11")
    if players_per_team == 11:
        return tuple(range(1, 12))
    return PLAYER_UNUM_PRIORITY[:players_per_team]


def parse_args_text(text: str | None) -> tuple[str, ...]:
    """空白区切りの引数文字列（例: `'--tactics-params a.json'`）をトークンタプルへ分解する。"""
    if not text or not text.strip():
        return ()
    return tuple(shlex.split(text))


def _reject_unknown_keys(data: Mapping[str, Any], allowed: frozenset[str], label: str) -> None:
    unknown = sorted(str(k) for k in data if k not in allowed)
    if unknown:
        raise ValueError(f"unknown {label} keys: {unknown} (allowed: {sorted(allowed)})")


def team_spec_from_dict(data: Mapping[str, Any], *, default_name: str) -> TeamSpec:
    """辞書から `TeamSpec` を生成する。"""
    if not isinstance(data, Mapping):
        raise ValueError("team preset must be a JSON object")
    _reject_unknown_keys(data, TEAM_PRESET_KEYS, "team preset")
    name = str(data.get("name", default_name))
    mode = str(data.get("mode", "dotnet"))
    raw_cmd = data.get("agent_cmd")
    agent_cmd: tuple[str, ...] | None = None
    if raw_cmd is not None:
        if isinstance(raw_cmd, str):
            agent_cmd = tuple(shlex.split(raw_cmd))
        elif isinstance(raw_cmd, Sequence) and not isinstance(raw_cmd, (bytes, bytearray)):
            agent_cmd = tuple(str(x) for x in raw_cmd)
        else:
            raise ValueError("agent_cmd must be a list of strings or a command string")
    raw_extra = data.get("extra_args", ())
    if isinstance(raw_extra, str):
        extra_args = tuple(shlex.split(raw_extra))
    elif isinstance(raw_extra, Sequence) and not isinstance(raw_extra, (bytes, bytearray)):
        extra_args = tuple(str(x) for x in raw_extra)
    else:
        raise ValueError("extra_args must be a list of strings or a command string")
    raw_types = data.get("robot_types")
    robot_types = tuple(int(x) for x in raw_types) if raw_types is not None else None
    raw_cwd = data.get("cwd")
    cwd = Path(raw_cwd) if raw_cwd is not None else None
    return TeamSpec(name=name, mode=mode, agent_cmd=agent_cmd, extra_args=extra_args, robot_types=robot_types, cwd=cwd)


def load_team_preset(path: str | Path, *, default_name: str = "Team") -> TeamSpec:
    """1 チーム分のプリセット JSON ファイルを読み込む。"""
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    return team_spec_from_dict(data, default_name=default_name)


def load_benchmark_preset(path: str | Path) -> tuple[TeamSpec, TeamSpec, dict[str, Any]]:
    """A/B 比較用プリセット JSON（`left` / `right` と任意の設定キー）を読み込む。"""
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if not isinstance(data, Mapping) or "left" not in data or "right" not in data:
        raise ValueError("benchmark preset JSON must be an object containing 'left' and 'right'")
    _reject_unknown_keys(data, BENCHMARK_PRESET_KEYS, "benchmark preset")
    team_a = team_spec_from_dict(data["left"], default_name="TeamA")
    team_b = team_spec_from_dict(data["right"], default_name="TeamB")
    overrides = {k: v for k, v in data.items() if k not in ("left", "right")}
    return team_a, team_b, overrides
