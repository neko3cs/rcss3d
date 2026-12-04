"""戦術パラメータ探索空間（.NET `TacticsParameters` の 18 係数と一致）。

キー・既定値・範囲は `src/agents/Rcss3d.Agent/Decision/TacticsParameters.cs` と同一。探索は [0, 1]^18 で行い、
評価時に実値へ戻す。`decode` は `passMinDistance < passMaxDistance`（.NET 側のクロス検証）を必ず満たすよう補正する。
"""

from __future__ import annotations

import json
import math
import random
from dataclasses import dataclass
from pathlib import Path
from typing import Mapping, Sequence

from cmaes.space import Param

INIT_MODES = ("default", "random")
PASS_GAP = 0.5  # passMinDistance と passMaxDistance の最小間隔の補正幅（m）


@dataclass(frozen=True)
class TacticsParameterSpace:
    params: tuple[Param, ...]
    task: str = "tactics"

    @property
    def names(self) -> list[str]:
        return [p.name for p in self.params]

    @property
    def dim(self) -> int:
        return len(self.params)

    def _param(self, name: str) -> Param:
        return next(p for p in self.params if p.name == name)

    def defaults(self) -> dict[str, float]:
        return {p.name: p.default for p in self.params}

    # ---- 変換 -----------------------------------------------------------------
    def decode(self, unit: Sequence[float]) -> dict[str, float]:
        """[0, 1]^dim（範囲外はクランプ）を実値の辞書へ。`passMinDistance < passMaxDistance` に補正する。"""
        if len(unit) != self.dim:
            raise ValueError(f"expected {self.dim} values, got {len(unit)}")
        values = {p.name: p.from_unit(float(u)) for p, u in zip(self.params, unit)}
        lo, hi = values["passMinDistance"], values["passMaxDistance"]
        if lo >= hi:
            hi_param = self._param("passMaxDistance")
            values["passMaxDistance"] = min(hi_param.high, lo + PASS_GAP)
        return values

    def encode(self, values: Mapping[str, float]) -> list[float]:
        """実値の辞書を [0, 1]^dim へ。欠けたキーは既定値、未知キーや範囲外は ValueError。"""
        self.validate_params(values)
        return [p.to_unit(values.get(p.name, p.default)) for p in self.params]

    def validate_params(self, values: Mapping[str, float]) -> None:
        unknown = sorted(set(values) - set(self.names))
        if unknown:
            raise ValueError(f"unknown tactics parameter(s): {', '.join(unknown)}")
        for p in self.params:
            if p.name not in values:
                continue
            v = values[p.name]
            if isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v):
                raise ValueError(f"parameter '{p.name}' must be a finite number (got {v!r})")
            if not p.low <= v <= p.high:
                raise ValueError(f"parameter '{p.name}'={v} outside [{p.low}, {p.high}]")
        merged = {**self.defaults(), **values}
        if merged["passMinDistance"] >= merged["passMaxDistance"]:
            raise ValueError("passMinDistance must be less than passMaxDistance")

    # ---- JSON -----------------------------------------------------------------
    def save_params(self, path: str | Path, values: Mapping[str, float]) -> None:
        self.validate_params(values)
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        body = {p.name: values[p.name] for p in self.params if p.name in values}
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(json.dumps(body, indent=2) + "\n")

    def load_params(self, path: str | Path) -> dict[str, float]:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
        if not isinstance(data, dict):
            raise ValueError("tactics parameter JSON must be an object")
        self.validate_params(data)
        return {k: float(v) for k, v in data.items()}

    # ---- 初期点 ---------------------------------------------------------------
    def initial_unit(self, mode: str = "default", seed: int = 1, init_params: str | Path | None = None) -> list[float]:
        """初期点（[0, 1]^dim）。`init_params` 指定時は `mode` より優先（記載のないキーは既定値）。"""
        if init_params is not None:
            return self.encode(self.load_params(init_params))
        if mode == "default":
            return self.encode(self.defaults())
        if mode == "random":
            rng = random.Random(seed)
            return [rng.random() for _ in range(self.dim)]
        raise ValueError(f"unknown init mode '{mode}' (expected one of: {', '.join(INIT_MODES)})")


# (name, default, low, high) — TacticsParameters.cs と同一
TACTICS_SPACE = TacticsParameterSpace(
    tuple(
        Param(*row)
        for row in [
            ("defenderBaseXOffset", 0.0, -3.0, 3.0),
            ("supporterBaseXOffset", 0.0, -3.0, 3.0),
            ("forwardBaseXOffset", 0.0, -3.0, 3.0),
            ("defenderShiftX", 0.5, 0.0, 1.2),
            ("defenderShiftY", 0.35, 0.0, 1.0),
            ("supporterShiftX", 0.65, 0.0, 1.2),
            ("supporterShiftY", 0.45, 0.0, 1.0),
            ("forwardShiftX", 0.8, 0.0, 1.2),
            ("forwardShiftY", 0.4, 0.0, 1.0),
            ("goalkeeperShiftY", 0.1, 0.0, 0.5),
            ("fallenPenalty", 3.0, 0.0, 10.0),
            ("laneBlockRadius", 0.8, 0.2, 2.5),
            ("shotBlockCheckDistance", 4.0, 1.0, 12.0),
            ("passMinDistance", 1.5, 0.5, 5.0),
            ("passMaxDistance", 8.0, 3.0, 15.0),
            ("passMinAdvance", 1.0, -2.0, 5.0),
            ("shootMaxDistance", 8.0, 2.0, 20.0),
            ("dribbleLookAhead", 2.0, 0.5, 6.0),
        ]
    )
)
