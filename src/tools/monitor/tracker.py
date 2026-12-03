"""モニター S 式（ヘッダ + RSG フルシーングラフ + RDS 差分）のパースと状態追跡。

メッセージ形式（rcssserver3d 0.7.2 の実機出力で確認）:
    ((time 0.02)(play_mode 3))                  ヘッダのみ（変化したキーだけを含む）
    (<header>)(RSG 0 1)((nd TRF (SLT ...) ...)) 初回フルシーングラフ（ノードは無名の `nd`）
    (<header>)(RDS 0 1)((nd (SLT ...)) (nd) ...) 差分: `(nd)` は変化なし、`(nd (SLT ..))` は変換更新
ノードは子リスト内の位置で対応づける。ボールは `soccerball` メッシュ、選手は `naobody*` メッシュ
（`resetMaterials matNum<N> matLeft|matRight matType<K> ...`）を持つノードで識別する。
"""

from __future__ import annotations

import math
import re
from dataclasses import dataclass, field

from .sexp import SExp, SExpError, parse_all

Matrix = tuple[float, ...]  # 行ベクトル規約の 4x4（要素 16 個、並進は 12..14）

_IDENTITY: Matrix = (1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0)
_AGENT_MESH = re.compile(r"naobody\d*\.obj$")


def _mat_mul(a: Matrix, b: Matrix) -> Matrix:
    return tuple(
        sum(a[r * 4 + k] * b[k * 4 + c] for k in range(4)) for r in range(4) for c in range(4)
    )


def _to_float(value: str) -> float:
    try:
        return float(value)
    except ValueError:
        return math.nan


@dataclass
class Node:
    kind: str | None = None
    slt: Matrix | None = None
    attrs: dict[str, list[SExp]] = field(default_factory=dict)
    children: list["Node"] = field(default_factory=list)

    def apply(self, expr: SExp) -> None:
        """`(nd ...)` を適用する。差分でも新規ノードでも同じ処理で扱える。"""
        if not isinstance(expr, list) or not expr or expr[0] != "nd":
            raise SExpError(f"not a node expression: {expr!r}")
        index = 0
        for item in expr[1:]:
            if isinstance(item, str):
                self.kind = item
            elif not item:
                continue
            elif item[0] == "nd":
                if index < len(self.children):
                    self.children[index].apply(item)
                else:
                    child = Node()
                    child.apply(item)
                    self.children.append(child)
                index += 1
            elif item[0] == "SLT":
                values = tuple(_to_float(v) for v in item[1:] if isinstance(v, str))
                if len(values) == 16:
                    self.slt = values
            elif isinstance(item[0], str):
                self.attrs[item[0]] = item[1:]

    def mesh(self) -> str | None:
        load = self.attrs.get("load")
        if self.kind == "StaticMesh" and load and isinstance(load[0], str):
            return load[0]
        return None

    def materials(self) -> list[str]:
        return [m for m in self.attrs.get("resetMaterials", []) if isinstance(m, str)]


@dataclass(frozen=True)
class AgentState:
    team: str  # "Left" | "Right"
    unum: int
    pos: tuple[float, float, float]
    yaw_deg: float
    type: int | None = None


class MonitorTracker:
    """メッセージ文字列を順に `feed` し、最新のゲーム状態とシーングラフを保持する。"""

    def __init__(self) -> None:
        self.header: dict[str, list[SExp]] = {}
        self.roots = Node()
        self.has_scene = False
        self.messages = 0

    # ---- 取り込み -------------------------------------------------------------
    def feed(self, message: str) -> None:
        exprs = parse_all(message)
        if not exprs:
            return
        self._apply_header(exprs[0])
        if len(exprs) >= 3 and isinstance(exprs[1], list) and exprs[1] and exprs[1][0] in ("RSG", "RDS"):
            if exprs[1][0] == "RSG":
                self.roots = Node()
            self._apply_scene(exprs[2])
            if exprs[1][0] == "RSG":
                self.has_scene = True
        self.messages += 1

    def _apply_header(self, expr: SExp) -> None:
        if not isinstance(expr, list):
            return
        for entry in expr:
            if isinstance(entry, list) and entry and isinstance(entry[0], str):
                self.header[entry[0]] = entry[1:]

    def _apply_scene(self, expr: SExp) -> None:
        if isinstance(expr, list):
            self.roots.apply(["nd", *expr])

    # ---- ゲーム状態 -----------------------------------------------------------
    def _scalar(self, key: str) -> str | None:
        value = self.header.get(key)
        return value[0] if value and isinstance(value[0], str) else None

    def _float(self, key: str) -> float | None:
        v = self._scalar(key)
        return None if v is None else _to_float(v)

    def _int(self, key: str) -> int | None:
        v = self._float(key)
        return None if v is None or math.isnan(v) else int(v)

    @property
    def time(self) -> float | None:
        return self._float("time")

    @property
    def half(self) -> int | None:
        return self._int("half")

    @property
    def score_left(self) -> int | None:
        return self._int("score_left")

    @property
    def score_right(self) -> int | None:
        return self._int("score_right")

    @property
    def team_left(self) -> str | None:
        return self._scalar("team_left")

    @property
    def team_right(self) -> str | None:
        return self._scalar("team_right")

    @property
    def play_modes(self) -> list[str]:
        return [m for m in self.header.get("play_modes", []) if isinstance(m, str)]

    @property
    def play_mode_index(self) -> int | None:
        return self._int("play_mode")

    @property
    def play_mode(self) -> str | None:
        index, modes = self.play_mode_index, self.play_modes
        return modes[index] if index is not None and 0 <= index < len(modes) else None

    # ---- シーングラフから取得する座標 ------------------------------------------
    def _walk(self):
        """根から各ノードまでの [(ノード, 世界行列), ...] を深さ優先で返す。"""
        stack = [([], self.roots, _IDENTITY)]
        while stack:
            path, node, parent_world = stack.pop()
            world = _mat_mul(node.slt, parent_world) if node.slt else parent_world
            here = [*path, (node, world)]
            yield here
            for child in reversed(node.children):
                stack.append((here, child, world))

    def ball_position(self) -> tuple[float, float, float] | None:
        for path in self._walk():
            node, world = path[-1]
            mesh = node.mesh()
            if mesh and "soccerball" in mesh:
                return world[12], world[13], world[14]
        return None

    def agents(self) -> list[AgentState]:
        found: dict[tuple[str, int], AgentState] = {}
        for path in self._walk():
            node, world = path[-1]
            mesh = node.mesh()
            if not mesh or not _AGENT_MESH.search(mesh):
                continue
            team = unum = type_ = None
            for token in node.materials():
                if token == "matLeft":
                    team = "Left"
                elif token == "matRight":
                    team = "Right"
                elif (m := re.fullmatch(r"matNum(\d+)", token)):
                    unum = int(m.group(1))
                elif (m := re.fullmatch(r"matType(\d+)", token)):
                    type_ = int(m.group(1))
            if team is None or unum is None:
                continue
            # [胴体 TRF, メッシュ補正 TRF, StaticMesh] の並びなので、胴体 TRF の姿勢を選手姿勢とする
            pose = path[max(len(path) - 3, 0)][1]
            # SimSpark NAO 胴体はローカル +Y が正面・+X が右。SLT は行ベクトル 4x4 なので
            # 行 1 (pose[4], pose[5]) が正面方向。yaw は set_agent(rot=...) と同じ 0°=+X・反時計回り正
            yaw = math.degrees(math.atan2(pose[5], pose[4]))
            found[(team, unum)] = AgentState(
                team, unum, (world[12], world[13], world[14]), yaw, type_
            )
        return [found[k] for k in sorted(found)]
