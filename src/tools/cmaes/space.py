"""探索空間: パラメータの範囲定義、[0, 1] 正規化／逆正規化、JSON 入出力。

キーは .NET 側 `WalkParameters` / `KickParameters` / `GetUpParameters` の camelCase 名。既定値はロボットタイプ 0 の値で、
`tests/fixtures/*.json`（`Rcss3d.Agent --dump-default-params` の出力）と一致することをテストで保証する。
JSON は最適化対象のキーだけを書く（.NET 側は記載のないキーを既定値のまま保つ部分上書き）。
"""

from __future__ import annotations

import json
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Mapping, Sequence


@dataclass(frozen=True)
class Param:
    name: str
    default: float
    low: float
    high: float

    def __post_init__(self) -> None:
        if not (math.isfinite(self.low) and math.isfinite(self.high) and self.low < self.high):
            raise ValueError(f"{self.name}: invalid range [{self.low}, {self.high}]")
        if not self.low <= self.default <= self.high:
            raise ValueError(f"{self.name}: default {self.default} outside [{self.low}, {self.high}]")

    def to_unit(self, value: float) -> float:
        """実値を [0, 1] へ正規化する（範囲外はクランプ）。"""
        return min(1.0, max(0.0, (value - self.low) / (self.high - self.low)))

    def from_unit(self, unit: float) -> float:
        """[0, 1] の値を実値へ戻す（範囲外はクランプ）。"""
        unit = min(1.0, max(0.0, unit))
        return self.high if unit >= 1.0 else self.low + unit * (self.high - self.low)


@dataclass(frozen=True)
class SearchSpace:
    task: str
    params: tuple[Param, ...]

    @property
    def names(self) -> list[str]:
        return [p.name for p in self.params]

    @property
    def dim(self) -> int:
        return len(self.params)

    def defaults(self) -> dict[str, float]:
        return {p.name: p.default for p in self.params}

    def encode(self, values: Mapping[str, float]) -> list[float]:
        """実値の辞書を [0, 1]^dim へ。欠けたキーは既定値、未知キーは ValueError。"""
        self.validate(values)
        return [p.to_unit(values.get(p.name, p.default)) for p in self.params]

    def decode(self, unit: Sequence[float]) -> dict[str, float]:
        """[0, 1]^dim（範囲外はクランプ）を実値の辞書へ。"""
        if len(unit) != self.dim:
            raise ValueError(f"expected {self.dim} values, got {len(unit)}")
        return {p.name: p.from_unit(float(u)) for p, u in zip(self.params, unit)}

    def validate(self, values: Mapping[str, float]) -> None:
        unknown = sorted(set(values) - set(self.names))
        if unknown:
            raise ValueError(f"unknown parameter(s) for task '{self.task}': {', '.join(unknown)}")
        for key, value in values.items():
            if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
                raise ValueError(f"parameter '{key}' must be a finite number (got {value!r})")

    # ---- JSON ---------------------------------------------------------------
    def to_json(self, values: Mapping[str, float]) -> str:
        self.validate(values)
        return json.dumps({p.name: values[p.name] for p in self.params if p.name in values}, indent=2) + "\n"

    def save_json(self, path: str | Path, values: Mapping[str, float]) -> None:
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(self.to_json(values))

    def parse_json(self, text: str) -> dict[str, float]:
        data = json.loads(text)
        if not isinstance(data, dict):
            raise ValueError("parameter JSON must be an object")
        self.validate(data)
        return {k: float(v) for k, v in data.items()}

    def load_json(self, path: str | Path) -> dict[str, float]:
        return self.parse_json(Path(path).read_text(encoding="utf-8"))


def _space(task: str, rows: Sequence[tuple[str, float, float, float]]) -> SearchSpace:
    return SearchSpace(task, tuple(Param(*row) for row in rows))


# (name, default(type 0), low, high)
WALK_SPACE = _space(
    "walk",
    [
        ("stepPeriod", 0.30, 0.22, 0.45),
        ("stepHeight", 0.03, 0.015, 0.05),
        ("swayAmplitude", 0.025, 0.010, 0.040),
        ("maxStepX", 0.04, 0.02, 0.07),
        ("stanceAnkleZ", -0.291, -0.305, -0.255),
        ("footXOffset", -0.01, -0.04, 0.02),
        ("footYOffset", 0.06325, 0.055, 0.085),
        ("footPitchDeg", 0.0, -8.0, 8.0),
        ("commandRampPerStep", 0.2, 0.05, 0.5),
        ("armSwingDeg", 15.0, 0.0, 30.0),
        ("gain", 0.4, 0.2, 0.7),
    ],
)

KICK_SPACE = _space(
    "kick",
    [
        ("leanTime", 0.22, 0.12, 0.35),
        ("swingTime", 0.12, 0.06, 0.20),
        ("retractTime", 0.25, 0.15, 0.40),
        ("recoverTime", 0.30, 0.20, 0.50),
        ("leanKickHipPitchDeg", 65.0, 45.0, 85.0),
        ("leanKickKneeDeg", -115.0, -130.0, -95.0),
        ("leanSupportKneeDeg", -60.0, -80.0, -45.0),
        ("leanSupportAnklePitchDeg", 60.0, 40.0, 70.0),
        ("swingHipYawDeg", -45.0, -60.0, -30.0),
        ("swingHipPitchDeg", 80.0, 60.0, 100.0),
        ("swingKneeDeg", 0.0, -20.0, 0.0),
        ("swingSupportHipPitchDeg", -25.0, -40.0, -10.0),
        ("gain", 0.7, 0.4, 0.9),
    ],
)

GETUP_SPACE = _space(
    "getup",
    [
        ("motionTimeScale", 1.0, 0.6, 1.5),
        ("zeroSettleTime", 0.3, 0.1, 0.5),
        ("crouchTime", 0.35, 0.2, 0.6),
        ("midStandTime", 0.40, 0.2, 0.7),
        ("standTime", 0.40, 0.2, 0.7),
        ("crouchHipPitchDeg", 55.0, 40.0, 70.0),
        ("crouchKneeDeg", -90.0, -110.0, -70.0),
        ("crouchAnklePitchDeg", 48.0, 35.0, 60.0),
        ("crouchArmPitchDeg", 60.0, 30.0, 90.0),
        ("midHipPitchDeg", 20.0, 10.0, 35.0),
        ("midKneeDeg", -35.0, -55.0, -20.0),
        ("midAnklePitchDeg", 20.0, 10.0, 35.0),
        ("gain", 0.7, 0.4, 0.9),
    ],
)

SPACES: dict[str, SearchSpace] = {s.task: s for s in (WALK_SPACE, KICK_SPACE, GETUP_SPACE)}


def get_space(task: str) -> SearchSpace:
    try:
        return SPACES[task]
    except KeyError:
        raise ValueError(f"unknown task '{task}' (expected one of: {', '.join(SPACES)})") from None
