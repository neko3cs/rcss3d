"""初期シード生成（探索を [0, 1]^dim の 1 点から始める）。

- default: 現行既定値（既存スキルのパラメータ）から。ベースラインの改善を狙う。
- rough: あえて粗め・控えめな範囲中央（全次元 0.5）から。卒論知見の「既定値に近すぎる局所解を避ける」ため。
- random: 探索範囲内の一様ランダム点。
- init-params: 任意 JSON（部分指定可、記載のないキーは既定値）を初期点にする。
"""

from __future__ import annotations

import random
from pathlib import Path

from .space import SearchSpace

INIT_MODES = ("default", "rough", "random")


def initial_point(
    space: SearchSpace,
    mode: str = "default",
    rng: random.Random | None = None,
    init_params: str | Path | None = None,
) -> list[float]:
    """初期点（[0, 1]^dim）を返す。`init_params` 指定時は `mode` より優先する。"""
    if init_params is not None:
        return space.encode(space.load_json(init_params))
    if mode == "default":
        return space.encode(space.defaults())
    if mode == "rough":
        return [0.5] * space.dim
    if mode == "random":
        rng = rng or random.Random()
        return [rng.random() for _ in range(space.dim)]
    raise ValueError(f"unknown init mode '{mode}' (expected one of: {', '.join(INIT_MODES)})")
