"""既存の歩行・キック・起き上がりスキルの連続パラメータを CMA-ES で最適化するツール群。

構成: `space`（探索空間・[0, 1] 正規化・JSON）、`seeds`（初期点）、`evaluators`（評価関数・エピソード評価器）、
`episodes`（モニターポート + .NET エージェントによる実機エピソード）、`optimizer`（CMA-ES ランナー）、
`run_cmaes`（CLI）。パラメータ JSON のキーは .NET 側 `SkillParameterFiles` の camelCase と一致する。
"""

from .evaluators import Evaluation, EpisodeTrace, Evaluator, Sample, TASKS, create_evaluator
from .optimizer import OptimizerConfig, OptimizationResult, optimize
from .seeds import INIT_MODES, initial_point
from .space import Param, SearchSpace, get_space

__all__ = [
    "Evaluation",
    "EpisodeTrace",
    "Evaluator",
    "INIT_MODES",
    "OptimizationResult",
    "OptimizerConfig",
    "Param",
    "Sample",
    "SearchSpace",
    "TASKS",
    "create_evaluator",
    "get_space",
    "initial_point",
    "optimize",
]
