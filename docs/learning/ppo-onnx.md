# PPO + ONNX 歩行パイプライン（`src/tools/rl/` ⇔ `OnnxWalkSkill`）

> 全体像や手法の解説は [学習ガイド（docs/learning.md）](../learning.md) を参照してください。

Python（`gymnasium` + `stable-baselines3` + PyTorch）で左右対称性拡張 PPO と残差強化学習を回し、学習済み方策を `.onnx` に書き出してエージェントの `OnnxWalkSkill`（`Microsoft.ML.OnnxRuntime`）から 20ms 周期で推論します。

- レポート PDF: [PPO と ONNX による RCSS3D エージェントの二足歩行](../papers.md#ppoとonnxによるrcss3dエージェントの二足歩行)

---

## 1. 使い方

```bash
make server-fast                                        # 高速モードのサーバー
make rl-train RL_ARGS="--total-timesteps 200000 --export-onnx"   # 学習 → runs/rl/ppo/{model.zip,walk_policy.onnx}
make rl-eval RL_ARGS="--policy runs/rl/ppo/walk_policy.onnx --episodes 5 --command 1 0 0"   # Python 環境で実機評価
make agent AGENT_ARGS="--soccer --walk-onnx runs/rl/ppo/walk_policy.onnx"   # エージェントで推論
```

カリキュラム学習の例（フェーズ 1: 前進のみ → フェーズ 2: 全方位で継続学習）:

```bash
make rl-train RL_ARGS="--command-mode forward --total-timesteps 245760 --log-std-init -0.9 --checkpoint-freq 81920"
make rl-train RL_ARGS="--command-mode omni --resume runs/rl/ppo/model.zip --total-timesteps 1000000 --export-onnx"
```

### `rl-train` の主なオプション

| オプション | 内容 |
| --- | --- |
| `--command-mode forward\|omni` | 速度指令の生成。`forward` は前進のみ（forward ∈ [0.4, 1.0]、横・旋回 0）、`omni` は全方位ランダム（既定） |
| `--resume <model.zip>` | 保存済み `SymmetricPPO` から継続学習（通算ステップ数を引き継ぐ。`n_steps`・`batch_size`・学習率は保存値を使い、`--ent-coef` と対称性設定だけ上書き） |
| `--checkpoint-freq <steps>` | 通算 `steps` ごとに `<save-dir>/checkpoints/model_<steps>.zip` を保存（0 で無効） |
| `--log-std-init <float>` | 行動分布の初期 log 標準偏差（既定 `-1.0` = std 約 0.37。新規学習時のみ有効）。22 関節の連続制御で std = 1.0 のままだと探索ノイズだけで転倒するため下げている |
| `--ent-coef <float>` | エントロピー係数（既定 `0.0`） |
| `--lr` / `--learning-rate`, `--n-steps`, `--batch-size` | PPO のハイパーパラメータ |
| `--num-envs <N>` | 並列環境数（既定 `1`）。2 以上で `SubprocVecEnv` を使い、環境 i はポート `agent-port + i` / `monitor-port + i` へ接続する |
| `--spawn-servers` / `--docker-image <image>` | `N` 台の高速 `rcssserver3d` コンテナ（`rcss3d-rl-<i>`）を自動起動・疎通待機し、終了時（例外・Ctrl+C 含む）に `docker rm -f` する |

並列学習の例（`make server-fast` は不要）:

```bash
make rl-train RL_ARGS="--num-envs 4 --spawn-servers --total-timesteps 1000000 --export-onnx"
```

1 回の PPO 更新は `n_steps × num_envs` ステップ分のロールアウトになるため、`num_envs` を増やすときは `--n-steps` を `2048 / num_envs` 程度に下げると更新頻度を従来に揃えられます（`batch_size` はロールアウト長の約数にします）。

### 評価・エージェント側の挙動

- **`rl-eval`（`src/tools/rl/eval_policy.py`）**: `.onnx`（onnxruntime）または `.zip`（`SymmetricPPO`）を `Rcss3dWalkEnv` 上で `--episodes` 回（既定 15 秒エピソード）実行し、直立時間・前進距離（開始時の向き基準）・最大横ブレ・転倒回数・平均報酬を表と JSON（`--json <path>` で保存）で出力します。`--command` 省略時は `--command-mode` で指令を生成します。
- **報酬（`env.py` の `RewardWeights`）**: 生存ボーナス＋直立姿勢（胴体高さ × 鉛直度）＋**直立時のみ**の速度追従（ガウス型。移動指令時は v = 0 の値を差し引いて正規化する 0 シフト方式で、静止では 0）＋旋回追従＋移動指令中の片足支持ボーナス − 胴体の傾き − 行動変化量 `||a_t − a_{t−1}||²`。転倒時は終端罰則。直立ゲート（胴体高さ `upright_z` 以上かつ加速度の鉛直成分 `min_upright_acc_z` 以上）で、倒れ込みながら速度報酬を稼ぐ局所解を塞いでいます。
- **エージェント組み込み（`--walk-onnx`）**: `--walk` または `--soccer` と併用します（FatProxy とは併用不可）。指定すると `WalkSkill` の代わりに `OnnxWalkSkill` を使い、`SkillExecutor`・各意思決定器・`JointSymmetry` はそのまま再利用します。未指定なら従来の解析的 IK 歩行です。
- **安全装置**: モデルが無い・壊れている・入出力が契約と違う場合は終了コード 2 で起動を拒否します。推論結果が非有限値なら直前の有効な行動を保持し、目標角は常に関節の可動範囲へクランプします。
- **対称性学習（`SymmetricPPO`）**: 通常の PPO 更新のあと、左右鏡像の一致損失 `symmetry_weight × MSE(π(mirror(o)), mirror(π(o)))` を最小化します（`--symmetry-weight 0` で通常の PPO）。

---

## 2. 観測・行動の契約（Python ⇔ .NET）

単一の定義は `src/tools/rl/spec.py`（C# 側は `OnnxWalkContract` / `OnnxWalkObservation`）。数値の一致は `src/tools/rl/contract.json`（`python src/tools/rl/spec.py` で再生成）を両言語のテストが検証します。ONNX の入力は `obs`（`[N, 45]`）、出力は `action`（`[N, 22]`、[-1, 1]）、すべて float32 です。

| 観測の範囲 | 内容 |
| --- | --- |
| 0..22 | 関節角 22（`hj1, hj2, laj1-4, raj1-4, llj1-6, rlj1-6` の順、論理座標、rad） |
| 22..25 / 25..28 | ジャイロ（deg/s × 0.01）/ 加速度（m/s² × 0.1）。サーバー胴体座標系 x = 右, y = 前, z = 上 |
| 28..34 / 34..40 | 左足 `lf` / 右足 `rf` の `FRP`（作用点 m × 10、力 N × 0.02）。接触なしは 0 |
| 40..43 | 速度指令 `(forward, sideways, turn)`（`WalkCommand` の [-1, 1] の比） |
| 43..45 | 歩行位相クロック `(sin 2πφ, cos 2πφ)`。φ ∈ [0, 1) は 2 ステップ（1 歩行周期）の位相で、前半が左支持・右遊脚 |

行動は `目標角 = 中立姿勢 + 倍率 × 行動`（脚は起き上がりの中間姿勢、腕は歩行の構えが中立。±1 は首 20°・その他 30°）を可動範囲でクランプし、P 制御（ゲイン 0.4、速度上限 6 rad/s）で関節速度へ変換します。ボール相対位置は含めず、歩行センサーと速度指令に絞っています。

- **残差学習（`base_mode`）**: ONNX の `metadata_props` に `base_mode`（`neutral` | `ik_walk`、無ければ `neutral`）を埋め込みます（`export_onnx.py --base-mode`、`train_ppo.py --base-mode` が自動設定）。`ik_walk` は `目標角 = 解析的 IK 歩行の目標角 + 倍率 × 行動`（±1 は首 10°・その他 15°）で、Python は `rl/ik_walk_base.py`（C# `WalkSkill` の移植。`--walk-params presets/cmaes/walk_type0.json` で CMA-ES 済みパラメータを使用可能）、C# 側は `OnnxWalkSkill` が `WalkSkill`（`--walk-params` があればそのパラメータ）をベースに自動で残差推論します。`eval_policy.py` も `--base-mode` 省略時はメタデータから判別します。
- **位相の求め方**: `ik_walk` は IK 歩行の周期位相（`WalkSkill.CurrentCyclePhase`、起動中は 0）。`neutral` はエピソード開始（C# 側は `Reset` 後最初の実行）からの経過時間 / 0.52 s。
- **報酬（追加分）**: 移動指令中・直立中に位相どおりの足だけが接地（`sin 2πφ > 0.2` で左のみ、`< -0.2` で右のみ）していれば `phase_contact_bonus`（0.15）、`ik_walk` では残差の大きさ `-0.01 × ||a||²`。
- **JointSymmetry**: 5 関節（`rlj2`/`rlj6`/`raj2`/`laj3`/`laj4`）の符号反転は通信境界だけで行います（C# 側は `Communication/JointSymmetry.cs`、Python は `rl/agent_client.py`）。`spec`・`env`・`symmetry`・`OnnxWalkSkill` は論理座標のみを扱います。
- **左右ミラー**: 論理座標では左右同名の関節は同じ値で鏡像姿勢になります（`Kinematics` の FK テストで確認）。例外は首ヨー `hj1`（符号反転）。センサーは x = 右 の鏡映（ジャイロ `(gx, -gy, -gz)`、加速度・足の点/力 `(-x, y, z)`、速度指令は sideways・turn を反転）。位相クロックは半周期シフト `(-sin, -cos)`。足のローカル座標系が胴体と同じ向き（x = 右）であることは実サーバー（`rcssserver3d`）で確認済みです。

---

## 3. テスト用フィクスチャ

`src/agents/Rcss3d.Agent.Tests/Fixtures/*.onnx`（各数 KB）は `make rl-fixtures` で再生成します（乱数重みの極小モデル、常に 0.5 / NaN を返すモデル、出力次元が契約違反のモデル、常に 0 を返す `base_mode = ik_walk` の残差モデル `walk_policy_residual_zero.onnx`）。

---

## 4. 学習済み方策プリセット（`presets/rl/walk_policy.onnx`、type 0）

```bash
make agent AGENT_ARGS="--walk-onnx presets/rl/walk_policy.onnx --walk-params presets/cmaes/walk_type0.json --walk 1 0 0"
```

- **方式**: **位相クロック（45 次元観測）＋残差 RL（`base_mode = ik_walk`）**。CMA-ES 最適化済み解析 IK 歩行（`presets/cmaes/walk_type0.json`）をベースに、PPO が ±15°（首 ±10°）の残差角を学習しています。ONNX の `metadata_props["base_mode"] = "ik_walk"` により、`OnnxWalkSkill` / `eval_policy.py` が自動で残差推論に切り替わります。
- **学習条件**: `make rl-train RL_ARGS="--num-envs 4 --spawn-servers --n-steps 512 --total-timesteps 262144 --base-mode ik_walk --walk-params presets/cmaes/walk_type0.json --command-mode forward --symmetry-weight 0.5 --log-std-init -2.0 --checkpoint-freq 65536 --export-onnx"`（4 並列 Docker コンテナ、128 更新、CPU 約 1,877 fps、約 2.3 分）。
- **報酬設計**: 直立ゲート付きの 0 シフト速度追従報酬（v = 0 で 0）、生存 0.4、姿勢 0.3、転倒ペナルティ −30、片足支持ボーナス 0.25、位相連動交互接地ボーナス 0.15、行動平滑化ペナルティ、残差 L2 ペナルティ −0.01。初期探索ノイズを `--log-std-init -2.0`（std ≈ 0.135、残差約 ±2°）に抑えて安定ベースから探索を開始しています。
- 読み込み・契約・範囲・推論時間は Python（`src/tools/rl/tests/test_rl_preset.py`）と C# 側（`OnnxWalkPresetTests`）でテストしています。

### 実サーバーでの評価（`make rl-eval`、15 秒エピソード × 5 回、type 0）

| 条件 | 直立時間 | 前進 | 最大横ブレ | 転倒 |
| --- | --- | --- | --- | --- |
| **ONNX 残差歩行** `--command 1 0 0`（5 回） | `15.00 s`（全 5 回完走） | 平均 **`6.02 m`**（`5.95–6.13 m`、約 0.40 m/s） | `1.15 m` | 0/5 |
| 比較: CMA-ES 解析 IK ベース単体（残差ゼロ、5 回） | `15.00 s`（全 5 回完走） | 平均 `4.14 m`（`4.08–4.16 m`、約 0.28 m/s） | `0.18 m` | 0/5 |
| ONNX 残差歩行 `--command 0 0 0`（3 回） | `15.00 s`（全 3 回完走） | 平均 `+0.89 m` | `0.45 m` | 0/3 |
| 参考: 旧プリセット（PR #41、中立姿勢ベース、5 回） | `15.00 s` | 平均 `+0.12 m` | `0.57 m` | 0/5 |
| 参考: 初版プリセット（PR #40、C# 評価 3 回） | `1.0–1.1 s` | `0.33–0.44 m` | `0.05–0.18 m` | 3/3 |

- 位相クロック＋残差 RL により、**15 秒間無転倒（0/5）を維持したまま前進距離 6.02 m（CMA-ES 単体 4.14 m 比 +45%）** を達成し、高速な前進歩行に到達しています。
- **今後の展開**: 現在は `--command-mode forward` で学習しているため、`--command 0 0 0` でわずかに前進ドリフト（+0.89 m）し、前進時の横ブレも CMA-ES 単体より大きくなります（最大 1.15 m）。横ブレ抑制の報酬調整や `--command-mode omni` での全方位継続学習（`--resume`）が次の課題です。
