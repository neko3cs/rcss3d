"""eval_policy CLI の集計ロジックを、偽リンクの `Rcss3dWalkEnv`（サーバーなし）で検証する。"""

import json

import numpy as np
import pytest

from rl import spec
from rl.env import EnvConfig, Rcss3dWalkEnv
from rl.eval_policy import EpisodeResult, load_policy, main, run_episode, summarize
from rl.tests.test_env import FakeAgent, FakeMonitor


def zero_policy(obs):
    return np.zeros(spec.ACT_DIM, dtype=np.float32)


def make_env(velocity=(0.5, 0.1), z=0.33, yaw=None, episode_steps=50):
    agent = FakeAgent()
    monitor = FakeMonitor(agent, velocity=velocity, z=z, yaw=yaw)
    return Rcss3dWalkEnv(agent, monitor, EnvConfig(settle_steps=0, episode_steps=episode_steps))


def test_run_episode_measures_upright_time_distance_and_lateral_drift():
    result = run_episode(make_env(), zero_policy, seed=0, command=[1.0, 0.0, 0.0])
    assert result.upright_time == pytest.approx(1.0) and not result.fell  # 50 ステップ × 0.02 s
    assert result.forward_distance == pytest.approx(0.5, abs=1e-6)
    assert result.max_lateral == pytest.approx(0.1, abs=1e-6)
    assert result.reward > 0.0


def test_distance_is_measured_along_the_starting_heading():
    result = run_episode(make_env(velocity=(0.0, -0.5), yaw=-90.0), zero_policy, seed=0)
    assert result.forward_distance == pytest.approx(0.5, abs=1e-6) and result.max_lateral == pytest.approx(0.0, abs=1e-6)


def test_fall_ends_the_episode_early_and_is_counted():
    result = run_episode(make_env(z=lambda t: 0.33 - t), zero_policy, seed=0)
    assert result.fell and result.upright_time < 0.2 and result.reward < 0.0


def test_summarize_aggregates_episode_results():
    results = [EpisodeResult(1.0, 0.5, 0.1, True, -10.0), EpisodeResult(3.0, 1.5, 0.3, False, 30.0)]
    assert summarize(results) == {
        "episodes": 2,
        "mean_upright_time": 2.0,
        "mean_forward_distance": 1.0,
        "max_lateral": 0.3,
        "falls": 1,
        "mean_reward": 10.0,
    }
    with pytest.raises(ValueError):
        summarize([])


def test_main_prints_a_table_and_json_and_writes_the_report(tmp_path, capsys):
    out = tmp_path / "eval.json"
    argv = ["--policy", "dummy.onnx", "--episodes", "3", "--command", "1", "0", "0", "--json", str(out)]
    assert main(argv, env_factory=lambda _: make_env(), policy_loader=lambda _: zero_policy) == 0
    stdout = capsys.readouterr().out
    assert "| 平均 |" in stdout
    report = json.loads(out.read_text(encoding="utf-8"))
    assert report["summary"]["episodes"] == 3 and report["summary"]["falls"] == 0 and len(report["episodes"]) == 3
    assert b"\r\n" not in out.read_bytes()
    assert json.loads(stdout.strip().splitlines()[-1]) == report


def test_main_rejects_non_positive_episodes(tmp_path, capsys):
    rc = main(["--policy", str(tmp_path / "dummy.onnx"), "--episodes", "0"])
    assert rc == 2
    assert "--episodes" in capsys.readouterr().err


def test_load_policy_runs_onnx_and_sb3_models(tmp_path):
    from rl.export_onnx import build_untrained_model, export_policy

    model = build_untrained_model(net_arch=(8,))
    zip_path = tmp_path / "model.zip"
    model.save(zip_path)
    onnx_path = export_policy(model, tmp_path / "p.onnx")
    obs = np.zeros(spec.OBS_DIM, dtype=np.float32)
    for path in (onnx_path, zip_path):
        action = load_policy(path)(obs)
        assert action.shape == (spec.ACT_DIM,) and np.isfinite(action).all()
    with pytest.raises(ValueError):
        load_policy(tmp_path / "p.pt")


def test_main_detects_the_base_mode_from_onnx_metadata_unless_given(tmp_path):
    from rl.export_onnx import build_constant_policy

    residual = build_constant_policy(tmp_path / "residual.onnx", 0.0, base_mode="ik_walk")
    neutral = build_constant_policy(tmp_path / "neutral.onnx", 0.0)
    seen = []

    def factory(args):
        seen.append(args.base_mode)
        agent = FakeAgent()
        return Rcss3dWalkEnv(agent, FakeMonitor(agent), EnvConfig(settle_steps=0, episode_steps=3, base_mode=args.base_mode))

    for argv in (["--policy", str(residual)], ["--policy", str(neutral)], ["--policy", str(residual), "--base-mode", "neutral"]):
        out = tmp_path / "r.json"
        assert main([*argv, "--episodes", "1", "--json", str(out)], env_factory=factory, policy_loader=lambda _: zero_policy) == 0
        assert json.loads(out.read_text(encoding="utf-8"))["base_mode"] == seen[-1]
    assert seen == ["ik_walk", "neutral", "neutral"]
    assert build_parser_base_mode_default() is None


def build_parser_base_mode_default():
    from rl.eval_policy import build_parser

    return build_parser().parse_args(["--policy", "p.onnx"]).base_mode


def test_walk_params_with_neutral_base_mode_warns_but_still_evaluates(tmp_path, capsys):
    argv = ["--policy", "dummy.zip", "--episodes", "1", "--walk-params", str(tmp_path / "walk.json")]
    assert main(argv, env_factory=lambda _: make_env(episode_steps=3), policy_loader=lambda _: zero_policy) == 0
    assert "--walk-params" in capsys.readouterr().err
    assert main([*argv, "--base-mode", "ik_walk"], env_factory=lambda _: make_env(episode_steps=3), policy_loader=lambda _: zero_policy) == 0
    assert "--walk-params" not in capsys.readouterr().err
