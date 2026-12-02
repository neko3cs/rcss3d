"""左右対称性を考慮した PPO（`SymmetricPPO`）。

通常の PPO 更新（`PPO.train`）のあと、同じロールアウトのバッファに対して鏡像一致の損失
`weight * MSE(π(mirror_obs(o)), mirror_act(π(o)))`（方策の決定的な平均行動、`spec.mirror_observation` / `spec.mirror_action`）を
`symmetry_epochs` 回ぶん追加で最小化する。`PPO.train` 本体は改変しないため SB3 のバージョン差に強い。
`symmetry_weight = 0` なら通常の PPO と同じ。
"""

from __future__ import annotations

import numpy as np
import torch
from stable_baselines3 import PPO

from .spec import mirror_action, mirror_observation


def symmetry_loss(policy, observations: torch.Tensor) -> torch.Tensor:
    """方策の平均行動の左右鏡像一致誤差（MSE）。"""
    mean = policy.get_distribution(observations).distribution.mean
    mirrored_mean = policy.get_distribution(mirror_observation(observations)).distribution.mean
    return torch.mean((mirrored_mean - mirror_action(mean)) ** 2)


class SymmetricPPO(PPO):
    """PPO の更新後に鏡像一致の損失で方策を引き寄せる。"""

    def __init__(self, *args, symmetry_weight: float = 1.0, symmetry_epochs: int = 1, **kwargs) -> None:
        if symmetry_weight < 0 or symmetry_epochs < 0:
            raise ValueError("symmetry_weight and symmetry_epochs must be non-negative")
        self.symmetry_weight = symmetry_weight
        self.symmetry_epochs = symmetry_epochs
        super().__init__(*args, **kwargs)

    def train(self) -> None:
        super().train()
        if self.symmetry_weight > 0 and self.symmetry_epochs > 0:
            self.logger.record("train/symmetry_loss", self.symmetry_pass())

    def symmetry_pass(self) -> float:
        """ロールアウトバッファ全体に対し、鏡像一致の損失を `symmetry_epochs` 周ぶん最小化し、最後の周の平均損失を返す。"""
        self.policy.set_training_mode(True)
        losses: list[float] = []
        for _ in range(self.symmetry_epochs):
            losses = []
            for batch in self.rollout_buffer.get(self.batch_size):
                raw_loss = symmetry_loss(self.policy, batch.observations)
                loss = self.symmetry_weight * raw_loss
                self.policy.optimizer.zero_grad()
                loss.backward()
                torch.nn.utils.clip_grad_norm_(self.policy.parameters(), self.max_grad_norm)
                self.policy.optimizer.step()
                losses.append(float(raw_loss.detach()))
        return float(np.mean(losses)) if losses else 0.0
