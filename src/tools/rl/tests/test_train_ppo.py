"""train_ppo CLI を、偽環境（サーバーなし）で端から端まで検証する。"""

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
