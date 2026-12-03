"""PPO で学習した歩行方策プリセット（presets/rl/walk_policy.onnx）: 契約どおりの入出力と有限で範囲内の行動。"""

from pathlib import Path

import numpy as np
import onnx
import onnxruntime as ort
import pytest

from rl import spec

PRESET = Path(__file__).resolve().parents[4] / "presets" / "rl" / "walk_policy.onnx"


@pytest.fixture(scope="module")
def session():
    assert PRESET.is_file(), f"missing preset: {PRESET}"
    return ort.InferenceSession(str(PRESET), providers=["CPUExecutionProvider"])


def test_preset_has_contract_io():
    model = onnx.load(str(PRESET))
    assert [i.name for i in model.graph.input] == ["obs"] and [o.name for o in model.graph.output] == ["action"]
    assert model.graph.input[0].type.tensor_type.shape.dim[1].dim_value == spec.OBS_DIM
    assert model.graph.output[0].type.tensor_type.shape.dim[1].dim_value == spec.ACT_DIM


def test_preset_outputs_finite_actions_within_bounds(session):
    zeros = np.zeros((1, spec.OBS_DIM), dtype=np.float32)
    random = np.random.default_rng(0).uniform(-1.0, 1.0, size=(8, spec.OBS_DIM)).astype(np.float32)
    for obs in (zeros, random):
        action = session.run(["action"], {"obs": obs})[0]
        assert action.shape == (obs.shape[0], spec.ACT_DIM)
        assert np.isfinite(action).all() and np.abs(action).max() <= 1.0
