"""学習済み SB3 PPO の方策（決定的な平均行動 `obs -> action`）を ONNX へ書き出す。

    uv run --project src/tools --group rl python src/tools/rl/export_onnx.py --model runs/rl/ppo/model.zip --out walk.onnx
    uv run --project src/tools --group rl python src/tools/rl/export_onnx.py --fresh --net-arch 16 --out tiny.onnx  # 煙テスト用
    uv run --project src/tools --group rl python src/tools/rl/export_onnx.py --constant 0.5 --out const.onnx  # 出力が一定のテスト用
    uv run --project src/tools --group rl python src/tools/rl/export_onnx.py --model model.zip --base-mode ik_walk --out residual.onnx

入力名 `obs`（`[N, OBS_DIM]`）、出力名 `action`（`[N, ACT_DIM]`、[-1, 1] にクリップ済み）。バッチ次元は動的。
書き出し後に onnxruntime の出力が PyTorch と一致することを検証する。.NET の `OnnxWalkSkill` が読み込む。
`metadata_props` の `base_mode`（`"neutral"` | `"ik_walk"`）で、行動が中立姿勢基準か IK 歩行への残差かを示す
（.NET `OnnxWalkSkill` と `eval_policy.py` が自動判別する）。
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

if __package__ in (None, ""):  # スクリプト直接実行時は src/tools を import パスへ追加する
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import gymnasium as gym
import numpy as np
import torch
from stable_baselines3 import PPO

from rl.spec import ACT_DIM, OBS_DIM

INPUT_NAME = "obs"
OUTPUT_NAME = "action"
OPSET = 17
BASE_MODE_KEY = "base_mode"
BASE_MODES = ("neutral", "ik_walk")


class ContractEnv(gym.Env):
    """契約どおりの空間だけを持つ空の環境（未学習モデルの生成用）。"""

    observation_space = gym.spaces.Box(-np.inf, np.inf, shape=(OBS_DIM,), dtype=np.float32)
    action_space = gym.spaces.Box(-1.0, 1.0, shape=(ACT_DIM,), dtype=np.float32)

    def reset(self, *, seed=None, options=None):
        super().reset(seed=seed)
        return np.zeros(OBS_DIM, dtype=np.float32), {}

    def step(self, action):
        return np.zeros(OBS_DIM, dtype=np.float32), 0.0, False, True, {}


class ActorMean(torch.nn.Module):
    """方策のアクター平均を [-1, 1] にクリップして返す決定的な写像。"""

    def __init__(self, policy) -> None:
        super().__init__()
        self.policy = policy

    def forward(self, obs: torch.Tensor) -> torch.Tensor:
        features = self.policy.extract_features(obs, self.policy.pi_features_extractor)
        latent = self.policy.mlp_extractor.forward_actor(features)
        return torch.clamp(self.policy.action_net(latent), -1.0, 1.0)


def build_untrained_model(seed: int = 0, net_arch: tuple[int, ...] = (64, 64), action_scale: float = 1.0) -> PPO:
    """未学習の PPO を作る。`action_scale` はアクター出力層の重みの倍率（出力を大きくして煙テストで差を見やすくする）。"""
    model = PPO(
        "MlpPolicy",
        ContractEnv(),
        seed=seed,
        device="cpu",
        policy_kwargs={"net_arch": {"pi": list(net_arch), "vf": list(net_arch)}},
    )
    if action_scale != 1.0:
        with torch.no_grad():
            model.policy.action_net.weight.mul_(action_scale)
    return model


def _check_base_mode(base_mode: str) -> None:
    if base_mode not in BASE_MODES:
        raise ValueError(f"base_mode must be one of {BASE_MODES}, got {base_mode!r}")


def write_base_mode(path: str | Path, base_mode: str) -> None:
    """ONNX の `metadata_props` に `base_mode` を書き込む（既存の値は置き換える）。"""
    import onnx

    _check_base_mode(base_mode)
    model = onnx.load(str(path))
    kept = [p for p in model.metadata_props if p.key != BASE_MODE_KEY]
    del model.metadata_props[:]
    model.metadata_props.extend(kept)
    prop = model.metadata_props.add()
    prop.key, prop.value = BASE_MODE_KEY, base_mode
    onnx.save(model, str(path))


def read_base_mode(path: str | Path) -> str:
    """ONNX の `metadata_props` から `base_mode` を読む（無ければ `"neutral"`）。"""
    import onnx

    model = onnx.load(str(path), load_external_data=False)
    for prop in model.metadata_props:
        if prop.key == BASE_MODE_KEY:
            _check_base_mode(prop.value)
            return prop.value
    return "neutral"


def export_policy(model: PPO, path: str | Path, verify: bool = True, base_mode: str = "neutral") -> Path:
    """方策を ONNX へ書き出し（`metadata_props` に `base_mode` を埋め込む）、`verify` なら PyTorch との一致を検証する。"""
    _check_base_mode(base_mode)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    actor = ActorMean(model.policy.to("cpu")).eval()
    dummy = torch.zeros(1, OBS_DIM, dtype=torch.float32)
    torch.onnx.export(
        actor,
        (dummy,),
        str(path),
        input_names=[INPUT_NAME],
        output_names=[OUTPUT_NAME],
        dynamic_axes={INPUT_NAME: {0: "batch"}, OUTPUT_NAME: {0: "batch"}},
        opset_version=OPSET,
        dynamo=False,
    )
    write_base_mode(path, base_mode)
    if verify:
        verify_parity(model, path)
    return path


def build_constant_policy(path: str | Path, value: float, act_dim: int = ACT_DIM, base_mode: str = "neutral") -> Path:
    """どんな観測でも全成分が `value` の行動を返す極小モデル（.NET の結合テスト用フィクスチャ。`nan`・不正な `act_dim` も作れる）。"""
    from onnx import TensorProto, checker, helper, numpy_helper

    _check_base_mode(base_mode)
    weight = numpy_helper.from_array(np.zeros((OBS_DIM, act_dim), dtype=np.float32), "w")
    bias = numpy_helper.from_array(np.full((act_dim,), value, dtype=np.float32), "b")
    graph = helper.make_graph(
        [helper.make_node("Gemm", [INPUT_NAME, "w", "b"], [OUTPUT_NAME])],
        "constant_policy",
        [helper.make_tensor_value_info(INPUT_NAME, TensorProto.FLOAT, ["batch", OBS_DIM])],
        [helper.make_tensor_value_info(OUTPUT_NAME, TensorProto.FLOAT, ["batch", act_dim])],
        [weight, bias],
    )
    model = helper.make_model(graph, opset_imports=[helper.make_opsetid("", OPSET)])
    model.ir_version = 8
    helper.set_model_props(model, {BASE_MODE_KEY: base_mode})
    checker.check_model(model)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(model.SerializeToString())
    return path


def verify_parity(model: PPO, path: str | Path, samples: int = 32, atol: float = 1e-5, seed: int = 0) -> float:
    """乱数観測で onnxruntime と PyTorch のアクター出力を比べ、最大絶対誤差を返す（`atol` 超過で例外）。"""
    import onnxruntime as ort

    obs = np.random.default_rng(seed).normal(size=(samples, OBS_DIM)).astype(np.float32)
    session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
    onnx_out = session.run([OUTPUT_NAME], {INPUT_NAME: obs})[0]
    with torch.no_grad():
        torch_out = ActorMean(model.policy).eval()(torch.as_tensor(obs)).numpy()
    diff = float(np.max(np.abs(onnx_out - torch_out)))
    if diff > atol:
        raise AssertionError(f"ONNX output differs from PyTorch actor: max |diff| = {diff:g} > {atol:g}")
    return diff


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    source = p.add_mutually_exclusive_group(required=True)
    source.add_argument("--model", type=Path, help="SB3 PPO の保存ファイル（.zip）")
    source.add_argument("--fresh", action="store_true", help="未学習モデルを書き出す（煙テスト・テスト用フィクスチャ）")
    source.add_argument("--constant", type=float, metavar="VALUE", help="全成分が VALUE の行動を常に返すモデルを書き出す（nan も可）")
    p.add_argument("--out", type=Path, required=True, help="出力 .onnx パス")
    p.add_argument("--seed", type=int, default=0, help="--fresh の乱数シード")
    p.add_argument("--net-arch", type=int, nargs="+", default=[64, 64], help="--fresh の隠れ層サイズ")
    p.add_argument("--action-scale", type=float, default=1.0, help="--fresh のアクター出力層の重み倍率")
    p.add_argument("--act-dim", type=int, default=ACT_DIM, help="--constant の出力次元（契約違反モデルの作成用）")
    p.add_argument("--base-mode", choices=BASE_MODES, default="neutral", help="行動の基準（neutral: 中立姿勢 / ik_walk: IK 歩行への残差）")
    args = p.parse_args(argv)

    if args.constant is not None:
        out = build_constant_policy(args.out, args.constant, args.act_dim, args.base_mode)
    else:
        model = PPO.load(args.model, device="cpu") if args.model else build_untrained_model(args.seed, tuple(args.net_arch), args.action_scale)
        out = export_policy(model, args.out, base_mode=args.base_mode)
    print(f"Exported {out} ({out.stat().st_size} bytes, base_mode={args.base_mode})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
