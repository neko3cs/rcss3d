"""Re-evaluate the defaults and archived candidate with the CMA-ES scoring code."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

REPORT = Path(__file__).resolve().parent
ROOT = REPORT.parents[1]
sys.path.insert(0, str(ROOT / "src" / "tools"))

from cmaes.episodes import MonitorEpisodeRunner, default_agent_command
from cmaes.evaluators import create_evaluator
from cmaes.space import get_space

CANDIDATES = {
    "walk": ROOT / "presets" / "cmaes" / "walk_type0.json",
    "kick": ROOT / "presets" / "cmaes" / "kick_type0.json",
    "getup": REPORT / "data" / "getup_candidate_type0.json",
}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("task", choices=CANDIDATES)
    task = parser.parse_args().task

    space = get_space(task)
    candidate = space.load_json(CANDIDATES[task])
    runner = MonitorEpisodeRunner(agent_command=default_agent_command(ROOT), robot_type=0)
    evaluator = create_evaluator(task, runner, episode_sec=15.0)
    for label, params in (("default", space.defaults()), ("candidate", candidate)):
        for trial in range(1, 4):
            report = {
                "task": task,
                "condition": label,
                "trial": trial,
            }
            result = evaluator.evaluate(params)
            report.update(score=result.score, metrics=result.metrics)
            print(json.dumps(report), flush=True)


if __name__ == "__main__":
    main()
