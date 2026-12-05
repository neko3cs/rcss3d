"""既存の歩行・キック・起き上がりスキルの連続パラメータを CMA-ES で最適化するツール群。

構成: `space`（探索空間・[0, 1] 正規化・JSON）、`seeds`（初期点）、`evaluators`（評価関数・エピソード評価器）、
`start`（初期配置とそのばらつき）、`episodes`（モニターポート + .NET エージェントによる実機エピソード）、
`parallel`（複数サーバーでの並列評価・サーバー異常時の復旧）、`optimizer`（CMA-ES ランナー）、
`run_cmaes`（学習 CLI）、`reeval_cmaes`（候補の再評価 CLI）。パラメータ JSON のキーは .NET 側 `SkillParameterFiles` の camelCase と一致する。
"""

from .evaluators import Evaluation, EpisodeTrace, Evaluator, Sample, TASKS, average_evaluations, create_evaluator
from .optimizer import OptimizerConfig, OptimizationResult, optimize
from .parallel import EvaluatorPool, RecoveringRunner
from .seeds import INIT_MODES, initial_point
from .space import Param, SearchSpace, get_space
from .start import StartNoise, StartPose, default_start

__all__ = [
    "Evaluation",
    "EpisodeTrace",
    "Evaluator",
    "EvaluatorPool",
    "INIT_MODES",
    "OptimizationResult",
    "OptimizerConfig",
    "Param",
    "RecoveringRunner",
    "Sample",
    "SearchSpace",
    "StartNoise",
    "StartPose",
    "TASKS",
    "average_evaluations",
    "create_evaluator",
    "default_start",
    "get_space",
    "initial_point",
    "optimize",
]
