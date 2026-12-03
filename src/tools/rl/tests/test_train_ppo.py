"""train_ppo CLI を、偽環境（サーバーなし）で端から端まで検証する。"""

import pytest

from rl.tests.conftest import RandomObsEnv
from rl.train_ppo import build_parser, main

QUICK = ["--total-timesteps", "64", "--n-steps", "64", "--batch-size", "32"]


def test_parser_defaults():
    args = build_parser().parse_args([])
    assert args.symmetry_weight == 1.0 and args.export_onnx is None and args.agent_port == 3100 and args.monitor_port == 3200


def test_training_saves_model_and_exports_onnx_to_the_default_path(tmp_path, capsys):
    assert main([*QUICK, "--save-dir", str(tmp_path), "--export-onnx"], env_factory=lambda _: RandomObsEnv()) == 0
    assert (tmp_path / "model.zip").exists() and (tmp_path / "walk_policy.onnx").exists()
    assert "Saved onnx" in capsys.readouterr().out


def test_explicit_onnx_path_and_no_export_by_default(tmp_path):
    target = tmp_path / "custom" / "p.onnx"
    assert main([*QUICK, "--save-dir", str(tmp_path / "a"), "--export-onnx", str(target)], env_factory=lambda _: RandomObsEnv()) == 0
    assert target.exists()
    assert main([*QUICK, "--save-dir", str(tmp_path / "b"), "--symmetry-weight", "0"], env_factory=lambda _: RandomObsEnv()) == 0
    assert not (tmp_path / "b" / "walk_policy.onnx").exists()


def test_connection_failure_returns_error_code_and_closes_the_env(tmp_path, capsys):
    class FailingEnv(RandomObsEnv):
        closed = False

        def reset(self, **kwargs):
            raise ConnectionError("no server")

        def close(self):
            FailingEnv.closed = True

    assert main([*QUICK, "--save-dir", str(tmp_path)], env_factory=lambda _: FailingEnv()) == 1
    assert FailingEnv.closed and "no server" in capsys.readouterr().err


def test_new_cli_options_have_backward_compatible_defaults():
    args = build_parser().parse_args(["--lr", "1e-4"])
    assert args.learning_rate == 1e-4 and args.resume is None and args.checkpoint_freq == 0
    assert args.command_mode == "omni" and args.ent_coef == 0.0 and args.log_std_init == -1.0
    assert build_parser().parse_args(["--command-mode", "forward"]).command_mode == "forward"


def test_make_env_passes_the_command_mode_to_the_env_config():
    from rl.train_ppo import make_env

    env = make_env(build_parser().parse_args(["--command-mode", "forward", "--episode-steps", "7"]))
    assert env.config.command_mode == "forward" and env.config.episode_steps == 7


def test_checkpoints_are_saved_every_freq_steps_and_resume_continues_the_step_count(tmp_path):
    from rl.symmetry import SymmetricPPO

    first = tmp_path / "first"
    assert main([*QUICK, "--total-timesteps", "128", "--save-dir", str(first), "--checkpoint-freq", "64"], env_factory=lambda _: RandomObsEnv()) == 0
    assert sorted(p.name for p in (first / "checkpoints").iterdir()) == ["model_128.zip", "model_64.zip"]

    second = tmp_path / "second"
    argv = [*QUICK, "--save-dir", str(second), "--resume", str(first / "model.zip"), "--checkpoint-freq", "64", "--ent-coef", "0.02"]
    assert main(argv, env_factory=lambda _: RandomObsEnv()) == 0
    resumed = SymmetricPPO.load(second / "model.zip", device="cpu")
    assert resumed.num_timesteps == 192 and resumed.ent_coef == 0.02
    assert [p.name for p in (second / "checkpoints").iterdir()] == ["model_192.zip"]


def test_log_std_init_sets_the_initial_action_std_of_the_policy(tmp_path):
    from rl.symmetry import SymmetricPPO

    argv = ["--total-timesteps", "1", "--n-steps", "64", "--batch-size", "32", "--save-dir", str(tmp_path), "--log-std-init", "-2.0", "--learning-rate", "0"]
    assert main(argv, env_factory=lambda _: RandomObsEnv()) == 0
    model = SymmetricPPO.load(tmp_path / "model.zip", device="cpu")
    assert model.policy_kwargs["log_std_init"] == -2.0
    assert model.policy.log_std.detach().numpy() == pytest.approx([-2.0] * 22)


def test_base_mode_and_walk_params_options_reach_the_env_and_the_onnx_metadata(tmp_path):
    from pathlib import Path

    from rl.export_onnx import read_base_mode
    from rl.train_ppo import make_env

    args = build_parser().parse_args([])
    assert args.base_mode == "neutral" and args.walk_params is None
    preset = Path(__file__).resolve().parents[4] / "presets" / "cmaes" / "walk_type0.json"
    env = make_env(build_parser().parse_args(["--base-mode", "ik_walk", "--walk-params", str(preset)]))
    assert env.config.base_mode == "ik_walk" and env.config.walk_params_path == preset and env.residual
    with pytest.raises(SystemExit):
        build_parser().parse_args(["--base-mode", "cpg"])

    assert main([*QUICK, "--save-dir", str(tmp_path), "--export-onnx", "--base-mode", "ik_walk"], env_factory=lambda _: RandomObsEnv()) == 0
    assert read_base_mode(tmp_path / "walk_policy.onnx") == "ik_walk"


def test_walk_params_with_neutral_base_mode_warns_but_still_trains(tmp_path, capsys):
    params = tmp_path / "walk.json"
    params.write_text("{}", encoding="utf-8")
    assert main([*QUICK, "--save-dir", str(tmp_path), "--walk-params", str(params)], env_factory=lambda _: RandomObsEnv()) == 0
    assert "--walk-params" in capsys.readouterr().err
    assert main([*QUICK, "--save-dir", str(tmp_path), "--base-mode", "ik_walk", "--walk-params", str(params)], env_factory=lambda _: RandomObsEnv()) == 0
    assert "--walk-params" not in capsys.readouterr().err
