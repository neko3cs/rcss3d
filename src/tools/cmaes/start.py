"""エピソードの初期配置と、そのばらつき（特定の初期条件だけで成功する候補を避けるため）。"""

from __future__ import annotations

import math
import random
from dataclasses import dataclass


@dataclass(frozen=True)
class StartPose:
    xy: tuple[float, float]  # 選手の位置 (m)
    yaw_deg: float  # 選手の向き (deg)
    ball: tuple[float, float, float]  # ボールの位置 (m)


# タスク別の既定の初期配置
DEFAULT_STARTS: dict[str, StartPose] = {
    "walk": StartPose((-3.0, 0.0), 0.0, (3.0, 3.0, 0.042)),
    "kick": StartPose((-0.6, 0.0), 0.0, (0.0, 0.0, 0.042)),
    "getup": StartPose((-3.0, 0.0), 0.0, (3.0, 3.0, 0.042)),
}


def default_start(task: str) -> StartPose:
    try:
        return DEFAULT_STARTS[task]
    except KeyError:
        raise ValueError(f"unknown task '{task}'") from None


@dataclass(frozen=True)
class StartNoise:
    """選手の初期位置・向きへ一様乱数のずれを加える（ボールは動かさないので、キックの距離は同じ基準で測れる）。"""

    xy_m: float = 0.0  # x・y それぞれ [-xy_m, xy_m] の一様乱数 (m)
    yaw_deg: float = 0.0  # 向きへ [-yaw_deg, yaw_deg] の一様乱数 (deg)

    def __post_init__(self) -> None:
        for name, value in (("xy_m", self.xy_m), ("yaw_deg", self.yaw_deg)):
            if not (math.isfinite(value) and value >= 0):
                raise ValueError(f"{name} must be >= 0")

    @property
    def active(self) -> bool:
        return self.xy_m > 0 or self.yaw_deg > 0

    def sample(self, task: str, rng: random.Random) -> StartPose:
        base = default_start(task)
        dx, dy = rng.uniform(-self.xy_m, self.xy_m), rng.uniform(-self.xy_m, self.xy_m)
        return StartPose((base.xy[0] + dx, base.xy[1] + dy), base.yaw_deg + rng.uniform(-self.yaw_deg, self.yaw_deg), base.ball)
