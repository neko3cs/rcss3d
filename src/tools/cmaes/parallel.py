"""複数サーバーでの並列評価と、サーバー異常時の自動復旧。

`EvaluatorPool` は評価器（サーバー 1 台につき 1 つ）を束ね、空いている評価器へ候補を順に割り当てる。
`RecoveringRunner` は試行が失敗したら担当サーバーを作り直して同じ試行をやり直す
（rcssserver3d は長時間の評価でまれに segfault する。#24 の戦術学習で発生）。
"""

from __future__ import annotations

import queue
from concurrent.futures import ThreadPoolExecutor
from typing import Callable, Mapping, Optional, Sequence, Tuple

from .evaluators import EpisodeRunner, EpisodeTrace, Evaluation, Evaluator, StopPredicate
from .start import StartPose

Job = Tuple[Mapping[str, float], Optional[int]]  # (パラメータ, 初期配置のシード)


class EvaluatorPool:
    """評価器の集まり。`evaluate_jobs` は (パラメータ, シード) の列を並列に評価し、入力と同じ順で結果を返す。"""

    def __init__(self, evaluators: Sequence[Evaluator]) -> None:
        if not evaluators:
            raise ValueError("evaluators must not be empty")
        tasks = {ev.task for ev in evaluators}
        if len(tasks) != 1:
            raise ValueError(f"all evaluators must share one task (got {sorted(tasks)})")
        self.task = evaluators[0].task
        self.evaluators = list(evaluators)

    @property
    def size(self) -> int:
        return len(self.evaluators)

    @property
    def episodes(self) -> int:
        """1 評価あたりの試行数（評価器が持っていなければ 1）。"""
        return int(getattr(self.evaluators[0], "episodes", 1))

    def evaluate_jobs(self, jobs: Sequence[Job]) -> list[Evaluation]:
        if self.size == 1:
            ev = self.evaluators[0]
            return [ev.evaluate(params, seed) for params, seed in jobs]
        free: queue.Queue[Evaluator] = queue.Queue()
        for ev in self.evaluators:
            free.put(ev)

        def work(job: Job) -> Evaluation:
            ev = free.get()
            try:
                return ev.evaluate(job[0], job[1])
            finally:
                free.put(ev)

        with ThreadPoolExecutor(max_workers=self.size, thread_name_prefix="cmaes-eval") as executor:
            return list(executor.map(work, jobs))

    def evaluate_batch(self, params_list: Sequence[Mapping[str, float]], seed: int | None) -> list[Evaluation]:
        """全候補を同じシード（同じ初期配置列）で評価する。"""
        return self.evaluate_jobs([(params, seed) for params in params_list])


class RecoveringRunner:
    """試行が失敗したら（例外、または観測が 1 つも取れない）サーバーを作り直して同じ試行をやり直す。

    やり直しても観測が取れない場合は、候補側（エージェントが起動しないなど）の問題とみなして空の観測を返し、
    最低スコアで評価させる。例外のままなら最後の例外を送出する。
    """

    def __init__(
        self,
        inner: EpisodeRunner,
        restart_server: Callable[[], None],
        max_retries: int = 2,
        log: Callable[[str], None] = print,
        name: str = "server",
    ) -> None:
        if max_retries < 1:
            raise ValueError("max_retries must be >= 1")
        self.inner = inner
        self.restart_server = restart_server
        self.max_retries = max_retries
        self.log = log
        self.name = name
        self.restarts = 0

    def run(
        self,
        task: str,
        params: Mapping[str, float],
        stop: StopPredicate,
        episode_sec: float,
        start: StartPose | None = None,
    ) -> EpisodeTrace:
        # ConnectionError / TimeoutError は OSError の派生。再起動の失敗もやり直し 1 回分として数える。
        error: Exception | None = None
        empty: EpisodeTrace | None = None
        for attempt in range(self.max_retries + 1):
            if attempt:
                self.restarts += 1
                self.log(f"[recover {self.name}] restarting server ({attempt}/{self.max_retries})")
                try:
                    self.restart_server()
                except (OSError, RuntimeError) as exc:
                    self.log(f"[recover {self.name}] server restart failed: {exc}")
                    error = exc
                    continue
            try:
                trace = self.inner.run(task, params, stop, episode_sec, start=start)
            except (OSError, RuntimeError) as exc:
                self.log(f"[recover {self.name}] episode failed: {exc}")
                error = exc
                continue
            if trace.samples:
                return trace
            self.log(f"[recover {self.name}] episode returned no samples")
            empty = trace
        if empty is not None:
            return empty
        assert error is not None
        raise error
