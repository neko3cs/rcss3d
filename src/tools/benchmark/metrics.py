"""ベンチマーク試合の指標収集・集計モデル。

モニターポート 3200 のフレーム列から以下を左右両チーム公平に計測する（外部ベースコード対応）:
- 勝敗・得失点（Goal_Left / Goal_Right）
- ボールの敵陣滞在率（PlayOn 中のボール x > 0 / x < 0 割合、平均 x）
- 転倒回数（胴体高さ z のヒステリシス付き直立→転倒エッジ検出）
- 反則による強制移動（reposition）回数（PlayOn 中の物理到達不能な水平瞬間移動を検出）
"""

from __future__ import annotations

import math
from dataclasses import dataclass
from typing import Any, Sequence

from monitor.tracker import AgentState

UPRIGHT_Z_THRESHOLD = 0.30  # これ以上で直立とみなす (m)
FALLEN_Z_THRESHOLD = 0.22  # これ以下が連続すると転倒とみなす (m)
FALL_CONFIRM_FRAMES = 3  # 転倒確定に必要な連続フレーム数
REPOSITION_JUMP_M = 1.5  # PlayOn 中にこの距離以上の水平ジャンプがあれば反則移動とみなす (m)
REPOSITION_GRACE_S = 0.5  # PlayOn 遷移直後の beam 反映猶予 (s)
PLAY_ON = "PlayOn"


@dataclass(frozen=True)
class MatchResult:
    """1 試合の計測結果（基準チーム A 対 相手チーム B 視点）。"""

    match_index: int
    swapped: bool  # True なら Team A が Right 側で出場（指標は Team A 視点へ正規化済み）
    team_a_score: int
    team_b_score: int
    team_a_attack_ratio: float  # Team A の敵陣にボールがあった割合 [0, 1]
    team_b_attack_ratio: float  # Team B の敵陣（Team A の自陣）にボールがあった割合 [0, 1]
    ball_x_mean: float  # Team A 基準のボール平均 x（相手ゴール方向が正）
    team_a_falls: int
    team_b_falls: int
    team_a_repositions: int
    team_b_repositions: int
    elapsed_sim_time: float
    ball_samples: int

    @property
    def score_diff(self) -> int:
        return self.team_a_score - self.team_b_score

    @property
    def outcome(self) -> str:
        if self.score_diff > 0:
            return "win"
        if self.score_diff < 0:
            return "loss"
        return "draw"

    def flipped(self, *, match_index: int | None = None, swapped: bool | None = None) -> "MatchResult":
        """左右を入れ替えた視点（Right 側だったチームを Team A 視点）へ反転する。"""
        return MatchResult(
            match_index=self.match_index if match_index is None else match_index,
            swapped=not self.swapped if swapped is None else swapped,
            team_a_score=self.team_b_score,
            team_b_score=self.team_a_score,
            team_a_attack_ratio=self.team_b_attack_ratio,
            team_b_attack_ratio=self.team_a_attack_ratio,
            ball_x_mean=-self.ball_x_mean,
            team_a_falls=self.team_b_falls,
            team_b_falls=self.team_a_falls,
            team_a_repositions=self.team_b_repositions,
            team_b_repositions=self.team_a_repositions,
            elapsed_sim_time=self.elapsed_sim_time,
            ball_samples=self.ball_samples,
        )

    def to_dict(self) -> dict[str, Any]:
        return {
            "match_index": self.match_index,
            "swapped": self.swapped,
            "team_a_score": self.team_a_score,
            "team_b_score": self.team_b_score,
            "score_diff": self.score_diff,
            "outcome": self.outcome,
            "team_a_attack_ratio": self.team_a_attack_ratio,
            "team_b_attack_ratio": self.team_b_attack_ratio,
            "ball_x_mean": self.ball_x_mean,
            "team_a_falls": self.team_a_falls,
            "team_b_falls": self.team_b_falls,
            "team_a_repositions": self.team_a_repositions,
            "team_b_repositions": self.team_b_repositions,
            "elapsed_sim_time": self.elapsed_sim_time,
            "ball_samples": self.ball_samples,
        }


@dataclass(frozen=True)
class BenchmarkSummary:
    """複数試合の集計サマリ（Team A 視点）。"""

    matches: int
    wins: int
    draws: int
    losses: int
    win_rate: float
    goals_for: int
    goals_against: int
    mean_score_diff: float
    mean_team_a_attack_ratio: float
    mean_team_b_attack_ratio: float
    mean_ball_x: float
    mean_team_a_falls: float
    mean_team_b_falls: float
    mean_team_a_repositions: float
    mean_team_b_repositions: float

    def to_dict(self) -> dict[str, Any]:
        return {
            "matches": self.matches,
            "wins": self.wins,
            "draws": self.draws,
            "losses": self.losses,
            "win_rate": self.win_rate,
            "goals_for": self.goals_for,
            "goals_against": self.goals_against,
            "mean_score_diff": self.mean_score_diff,
            "mean_team_a_attack_ratio": self.mean_team_a_attack_ratio,
            "mean_team_b_attack_ratio": self.mean_team_b_attack_ratio,
            "mean_ball_x": self.mean_ball_x,
            "mean_team_a_falls": self.mean_team_a_falls,
            "mean_team_b_falls": self.mean_team_b_falls,
            "mean_team_a_repositions": self.mean_team_a_repositions,
            "mean_team_b_repositions": self.mean_team_b_repositions,
        }


@dataclass(frozen=True)
class BenchmarkReport:
    """ベンチマーク全体の結果（チーム設定・サマリ・各試合詳細）。"""

    team_a_name: str
    team_b_name: str
    players_per_team: int
    halves: int
    half_duration_s: float
    swap_sides: bool
    summary: BenchmarkSummary
    matches: tuple[MatchResult, ...]

    def to_dict(self) -> dict[str, Any]:
        return {
            "team_a": self.team_a_name,
            "team_b": self.team_b_name,
            "players_per_team": self.players_per_team,
            "halves": self.halves,
            "half_duration_s": self.half_duration_s,
            "swap_sides": self.swap_sides,
            "summary": self.summary.to_dict(),
            "matches": [m.to_dict() for m in self.matches],
        }


@dataclass
class _AgentTrack:
    last_xy: tuple[float, float]
    last_time: float
    is_fallen: bool = False
    low_z_streak: int = 0


class MatchTelemetryCollector:
    """1 試合中のモニターフレーム列から Left / Right 視点の各種指標をオンライン集計する。"""

    def __init__(
        self,
        *,
        upright_z: float = UPRIGHT_Z_THRESHOLD,
        fallen_z: float = FALLEN_Z_THRESHOLD,
        fall_confirm_frames: int = FALL_CONFIRM_FRAMES,
        reposition_jump_m: float = REPOSITION_JUMP_M,
        reposition_grace_s: float = REPOSITION_GRACE_S,
    ) -> None:
        self._upright_z = upright_z
        self._fallen_z = fallen_z
        self._fall_confirm_frames = fall_confirm_frames
        self._reposition_jump_m = reposition_jump_m
        self._reposition_grace_s = reposition_grace_s

        self._ball_x_sum = 0.0
        self._left_attack_samples = 0
        self._right_attack_samples = 0
        self._ball_samples = 0

        self._falls: dict[str, int] = {"Left": 0, "Right": 0}
        self._repositions: dict[str, int] = {"Left": 0, "Right": 0}
        self._tracks: dict[tuple[str, int], _AgentTrack] = {}
        self._play_on_entered_at: float | None = None
        self._last_play_mode: str | None = None

    def on_play_reset(self) -> None:
        """ハーフタイムやゴール後の再 beam でプレーを再開する直前に呼び、位置追跡と PlayOn 遷移状態を初期化する。

        観測されない beam 区間をまたいで直前の PlayOn 状態が残ると、再 beam による座標ジャンプが
        反則移動（reposition）として誤カウントされるため。
        """
        self._last_play_mode = None
        self._play_on_entered_at = None
        self._tracks.clear()

    def observe(
        self,
        *,
        sim_time: float,
        play_mode: str | None,
        ball_pos: tuple[float, float, float] | None,
        agents: Sequence[AgentState],
    ) -> None:
        """1 フレーム分のサーバー状態を観測して指標を更新する。"""
        in_play = play_mode == PLAY_ON
        if in_play and self._last_play_mode != PLAY_ON:
            self._play_on_entered_at = sim_time
        elif not in_play:
            self._play_on_entered_at = None
        self._last_play_mode = play_mode

        if in_play and ball_pos is not None and math.isfinite(ball_pos[0]):
            self._ball_x_sum += ball_pos[0]
            self._ball_samples += 1
            if ball_pos[0] > 0.0:
                self._left_attack_samples += 1
            elif ball_pos[0] < 0.0:
                self._right_attack_samples += 1

        check_reposition = (
            in_play
            and self._play_on_entered_at is not None
            and (sim_time - self._play_on_entered_at) >= self._reposition_grace_s
        )
        for agent in agents:
            if agent.team not in self._falls:
                continue
            key = (agent.team, agent.unum)
            x, y, z = agent.pos
            if not (math.isfinite(x) and math.isfinite(y) and math.isfinite(z)):
                continue
            track = self._tracks.get(key)
            if track is None:
                self._tracks[key] = _AgentTrack((x, y), sim_time, is_fallen=(z <= self._fallen_z))
                continue

            # 反則による強制移動: PlayOn の定常進行中に 1 ステップで物理到達不能な瞬間移動を検出
            if check_reposition and sim_time > track.last_time:
                jump = math.hypot(x - track.last_xy[0], y - track.last_xy[1])
                if jump >= self._reposition_jump_m:
                    self._repositions[agent.team] += 1
            track.last_xy = (x, y)
            track.last_time = sim_time

            # 転倒検出（PlayOn 中のみカウント: beam やリセット時の姿勢変動を除外）
            if not in_play:
                track.low_z_streak = 0
                if z >= self._upright_z:
                    track.is_fallen = False
                continue

            if track.is_fallen:
                if z >= self._upright_z:
                    track.is_fallen = False
                    track.low_z_streak = 0
            else:
                if z <= self._fallen_z:
                    track.low_z_streak += 1
                    if track.low_z_streak >= self._fall_confirm_frames:
                        track.is_fallen = True
                        self._falls[agent.team] += 1
                else:
                    track.low_z_streak = 0

    def build_result(
        self,
        *,
        match_index: int,
        left_score: int,
        right_score: int,
        elapsed_sim_time: float,
    ) -> MatchResult:
        """Left チーム = Team A 視点の `MatchResult` を構築する。"""
        n = self._ball_samples
        return MatchResult(
            match_index=match_index,
            swapped=False,
            team_a_score=left_score,
            team_b_score=right_score,
            team_a_attack_ratio=(self._left_attack_samples / n) if n else 0.0,
            team_b_attack_ratio=(self._right_attack_samples / n) if n else 0.0,
            ball_x_mean=(self._ball_x_sum / n) if n else 0.0,
            team_a_falls=self._falls["Left"],
            team_b_falls=self._falls["Right"],
            team_a_repositions=self._repositions["Left"],
            team_b_repositions=self._repositions["Right"],
            elapsed_sim_time=elapsed_sim_time,
            ball_samples=n,
        )


def summarize_matches(matches: Sequence[MatchResult]) -> BenchmarkSummary:
    """複数試合（すべて Team A 視点）の集計サマリを算出する。"""
    n = len(matches)
    if n == 0:
        return BenchmarkSummary(0, 0, 0, 0, 0.0, 0, 0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0)
    wins = sum(1 for m in matches if m.score_diff > 0)
    losses = sum(1 for m in matches if m.score_diff < 0)
    draws = n - wins - losses
    goals_for = sum(m.team_a_score for m in matches)
    goals_against = sum(m.team_b_score for m in matches)
    return BenchmarkSummary(
        matches=n,
        wins=wins,
        draws=draws,
        losses=losses,
        win_rate=wins / n,
        goals_for=goals_for,
        goals_against=goals_against,
        mean_score_diff=sum(m.score_diff for m in matches) / n,
        mean_team_a_attack_ratio=sum(m.team_a_attack_ratio for m in matches) / n,
        mean_team_b_attack_ratio=sum(m.team_b_attack_ratio for m in matches) / n,
        mean_ball_x=sum(m.ball_x_mean for m in matches) / n,
        mean_team_a_falls=sum(m.team_a_falls for m in matches) / n,
        mean_team_b_falls=sum(m.team_b_falls for m in matches) / n,
        mean_team_a_repositions=sum(m.team_a_repositions for m in matches) / n,
        mean_team_b_repositions=sum(m.team_b_repositions for m in matches) / n,
    )
