"""PPO（左右対称性拡張）による歩行方策の学習と ONNX 書き出し。

構成: `spec`（Python/.NET 共通の観測・行動契約と左右ミラー）、`agent_client`（エージェントポート 3100 クライアントと
`JointSymmetry` 境界変換）、`env`（`Rcss3dWalkEnv`）、`symmetry`（`SymmetricPPO`）、`export_onnx`（方策の ONNX 書き出しと検証）、
`train_ppo`（CLI）。重い依存（torch 等）を持つモジュールはここでは import しない。
"""
