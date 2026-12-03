"""ONNX 書き出し: 入出力名・動的バッチ・PyTorch との一致・CLI。"""

import numpy as np
import onnx
import onnxruntime as ort
import pytest
import torch

from rl import spec
from rl.export_onnx import ActorMean, build_constant_policy, build_untrained_model, export_policy, main, verify_parity
from rl.symmetry import SymmetricPPO


def session(path):
    return ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])


def test_exported_model_has_contract_io_and_dynamic_batch(tmp_path):
    path = export_policy(build_untrained_model(0, (16,), 30.0), tmp_path / "walk.onnx")
    model = onnx.load(str(path))
    assert [i.name for i in model.graph.input] == ["obs"] and [o.name for o in model.graph.output] == ["action"]
    dims = [d.dim_value or d.dim_param for d in model.graph.input[0].type.tensor_type.shape.dim]
    assert dims[1] == spec.OBS_DIM and isinstance(dims[0], str)  # バッチは動的
    out_dims = [d.dim_value for d in model.graph.output[0].type.tensor_type.shape.dim]
    assert out_dims[1] == spec.ACT_DIM

    s = session(path)
    for batch in (1, 5):
        out = s.run(["action"], {"obs": np.zeros((batch, spec.OBS_DIM), dtype=np.float32)})[0]
        assert out.shape == (batch, spec.ACT_DIM) and out.dtype == np.float32


def test_onnx_output_matches_pytorch_actor_and_is_clipped(tmp_path):
    model = build_untrained_model(1, (16,), 400.0)
    path = export_policy(model, tmp_path / "walk.onnx")
    obs = np.random.default_rng(3).normal(size=(8, spec.OBS_DIM)).astype(np.float32)

    onnx_out = session(path).run(["action"], {"obs": obs})[0]
    with torch.no_grad():
        torch_out = ActorMean(model.policy).eval()(torch.as_tensor(obs)).numpy()
        raw_mean = model.policy.get_distribution(torch.as_tensor(obs)).distribution.mean.numpy()

    assert np.allclose(onnx_out, torch_out, atol=1e-5)
    assert np.abs(onnx_out).max() <= 1.0 and np.abs(raw_mean).max() > 1.0  # 出力は決定的な平均を [-1, 1] にクリップ
    assert verify_parity(model, path) < 1e-5


def test_trained_symmetric_ppo_policy_exports_with_parity(tmp_path, random_env):
    model = SymmetricPPO("MlpPolicy", random_env, n_steps=64, batch_size=32, n_epochs=1, device="cpu", seed=0)
    model.learn(total_timesteps=64)
    assert verify_parity(model, export_policy(model, tmp_path / "trained.onnx")) < 1e-5


def test_verify_parity_detects_a_mismatching_model(tmp_path):
    exported = build_untrained_model(0, (16,), 30.0)
    path = export_policy(exported, tmp_path / "walk.onnx")
    other = build_untrained_model(1, (16,), 30.0)
    with pytest.raises(AssertionError):
        verify_parity(other, path)


def test_tiny_model_stays_a_few_kilobytes_without_external_data(tmp_path):
    path = export_policy(build_untrained_model(0, (16,)), tmp_path / "tiny.onnx")
    assert path.stat().st_size < 16 * 1024
    assert [p.name for p in tmp_path.iterdir()] == ["tiny.onnx"]


def test_cli_exports_a_fresh_model_and_a_saved_model(tmp_path, capsys, random_env):
    fresh = tmp_path / "fresh.onnx"
    assert main(["--fresh", "--net-arch", "16", "--seed", "2", "--out", str(fresh)]) == 0
    assert fresh.exists() and "Exported" in capsys.readouterr().out

    model = SymmetricPPO("MlpPolicy", random_env, n_steps=64, batch_size=32, n_epochs=1, device="cpu", seed=0)
    model.save(tmp_path / "model.zip")
    saved = tmp_path / "saved.onnx"
    assert main(["--model", str(tmp_path / "model.zip"), "--out", str(saved)]) == 0
    assert saved.exists()


def test_constant_policy_returns_the_value_for_any_batch_and_supports_nan(tmp_path):
    path = build_constant_policy(tmp_path / "const.onnx", 0.5)
    out = session(path).run(["action"], {"obs": np.random.default_rng(0).normal(size=(3, spec.OBS_DIM)).astype(np.float32)})[0]
    assert out.shape == (3, spec.ACT_DIM) and np.all(out == 0.5)

    nan_out = session(build_constant_policy(tmp_path / "nan.onnx", float("nan"))).run(["action"], {"obs": np.zeros((1, spec.OBS_DIM), dtype=np.float32)})[0]
    assert np.isnan(nan_out).all()
    assert path.stat().st_size < 8 * 1024  # 重み [OBS_DIM, ACT_DIM] の float32 が大半


def test_cli_writes_constant_models_including_wrong_action_size(tmp_path):
    assert main(["--constant", "0.5", "--out", str(tmp_path / "c.onnx")]) == 0
    assert main(["--constant", "0", "--act-dim", "3", "--out", str(tmp_path / "bad.onnx")]) == 0
    out = session(tmp_path / "bad.onnx").run(["action"], {"obs": np.zeros((1, spec.OBS_DIM), dtype=np.float32)})[0]
    assert out.shape == (1, 3)


def test_export_embeds_the_base_mode_metadata(tmp_path):
    from rl.export_onnx import read_base_mode

    neutral = export_policy(build_untrained_model(0, (8,)), tmp_path / "neutral.onnx")
    residual = export_policy(build_untrained_model(0, (8,)), tmp_path / "residual.onnx", base_mode="ik_walk")
    assert read_base_mode(neutral) == "neutral" and read_base_mode(residual) == "ik_walk"
    assert {p.key: p.value for p in onnx.load(str(residual)).metadata_props}["base_mode"] == "ik_walk"
    assert session(residual).get_modelmeta().custom_metadata_map["base_mode"] == "ik_walk"  # .NET の CustomMetadataMap と同じ経路
    with pytest.raises(ValueError):
        export_policy(build_untrained_model(0, (8,)), tmp_path / "bad.onnx", base_mode="cpg")


def test_read_base_mode_defaults_to_neutral_without_metadata(tmp_path):
    from rl.export_onnx import read_base_mode, write_base_mode

    path = build_constant_policy(tmp_path / "c.onnx", 0.0)
    model = onnx.load(str(path))
    del model.metadata_props[:]
    onnx.save(model, str(path))
    assert read_base_mode(path) == "neutral"
    write_base_mode(path, "ik_walk")
    write_base_mode(path, "ik_walk")  # 上書きしても重複しない
    assert [p.key for p in onnx.load(str(path)).metadata_props] == ["base_mode"] and read_base_mode(path) == "ik_walk"


def test_cli_writes_a_residual_constant_fixture(tmp_path, capsys):
    from rl.export_onnx import read_base_mode

    path = tmp_path / "residual_zero.onnx"
    assert main(["--constant", "0", "--base-mode", "ik_walk", "--out", str(path)]) == 0
    assert read_base_mode(path) == "ik_walk" and "base_mode=ik_walk" in capsys.readouterr().out
    out = session(path).run(["action"], {"obs": np.ones((2, spec.OBS_DIM), dtype=np.float32)})[0]
    assert out.shape == (2, spec.ACT_DIM) and not out.any()
