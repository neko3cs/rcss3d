# 学習手法・ツール調査メモ

RCSS3D（RoboCup 3D Soccer Simulation）エージェントに機械学習・最適化を導入する際の**学習項目・使用ツール／ライブラリ・効果と特徴**をまとめたドキュメントです。  
本リポジトリの .NET 11 エージェント（6 層アーキテクチャ・`ISkill` 差し替え可能・FatProxy 対応済み）への組み込み方も併せて整理しています。

---

## 1. 学習項目・ツール・特徴の一覧

| 層 / 分野 | 学習項目 | 主なアルゴリズム | 代表的なツール / ライブラリ | 効果・特徴 |
| --- | --- | --- | --- | --- |
| **① 既存モーション・制御器のパラメータ最適化** | ・**起き上がり**（キーフレーム角・時間・ゲイン）<br>・**IK 歩行**（歩幅・周期・腰高・位相）<br>・**キック**（飛距離・直進性・蹴り後の安定化）<br>・**フォーメーション係数**（シフト比率・ロール閾値） | **CMA-ES**、ベイズ最適化（TPE） | Python: `cma` (`pycma`), `optuna`, `nevergrad` | ・10〜50 次元程度の連続パラメータに強く、収束が速い<br>・エピソード末の評価値（移動距離・復帰時間・飛距離）だけで最適化でき、報酬設計が簡単<br>・既存の `WalkSkill` / `KeyframeSkill` の構造を保ったまま性能を引き上げられる |
| **② 低レベルスキルプリミティブの直接学習** | ・**全方位高速歩行 / スプリント**<br>・**ドリブル**（ボール保持反則回避＋運搬）<br>・**スプリントキック**（走行中の蹴り出し）<br>・**プッシュリカバリ**（接触・押し合い耐性）<br>・**任意姿勢からの起き上がり** | **PPO**（特に左右対称性拡張 PPO）、SAC | Python: `gymnasium`, `stable-baselines3`, `torch`（PyTorch）, `rl_games`<br>推論（.NET）: `Microsoft.ML.OnnxRuntime` | ・センサー入力（関節角・ジャイロ・加速度・足圧・ボール相対位置）から毎サイクル目標角を出す**フィードバック制御**を獲得できる<br>・外乱や接触に対する耐性がオープンループのキーフレームより圧倒的に高い<br>・学習済み方策を ONNX で出力すれば .NET 側からそのまま高速推論できる |
| **③ 知覚・世界モデル** | ・**ボール軌道予測**（転がり摩擦・バウンドの非線形予測）<br>・**視覚ノイズ補正 / 自己位置補正** | 教師あり学習（MLP / GRU / TCN） | Python: `torch`, `scikit-learn`, `onnx` / `onnxruntime` | ・モニターポート `3200` から取得したサーバー真値を教師データにできる<br>・物理モデル単体では近似しにくいバウンドやノイズ特性を吸収できる |
| **④ チーム戦術・協調（高レベル意思決定）** | ・**パス / シュート / ドリブル選択**<br>・**動的ポジショニング / フォーメーション**<br>・**2vs2・3vs3 プレス・連携** | **階層型 MARL**（MAPPO / QMIX）、自己対戦（Self-Play） | Python: `pettingzoo`, `ray[rllib]`, `torchrl`, `stable-baselines3` | ・低レベルスキルを固定して上位行動だけ学習することで探索空間を抑えられる<br>・**FatProxy（`--fat-proxy`）** を使うと転倒・物理制御を切り離して戦術のみを高速学習できる |

---

## 2. 代表的アプローチの使い分け

### CMA-ES（共分散行列適応進化戦略）
- **向いている対象**: `WalkParameters`、`KickMotions`、`GetUpMotions`、フォーメーションのシフト係数など、**パラメータ数が数十個以下**のチューニング。
- **強み**: 勾配不要・並列評価しやすく、ローカル環境（Apple Silicon Mac 上の Docker `rcssserver3d`）でも現実的な時間で成果が出る。
- **限界**: センサーに応じた毎サイクルの反射的バランス制御（押されて踏ん張る等）は表現しにくい。

### PPO（近接方策最適化）＋ 対称性拡張
- **向いている対象**: 高速スプリント、ドリブル、スプリントキック、プッシュリカバリなど、**連続制御かつ外乱耐性が必要なスキル**。
- **強み**: 近年の世界大会上位チーム（FC Portugal・magmaOffenburg 等）の主力。左右対称性を利用して観測・行動を反転増強する **Symmetry-aware PPO** により、サンプル効率を高めつつ左右バランスの良い方策を学習できる。
- **注意点**: 報酬設計（前進速度・直立維持・エネルギー・反則ペナルティのバランス）と大量のシミュレーションステップが必要になる。

### 階層型 MARL（Hierarchical Multi-Agent RL）
- **向いている対象**: 複数選手でのプレス、パスワーク、スペースメイクなどの協調行動。
- **強み**: 低レベル制御（歩行・キック）をフリーズしたスキルプリミティブとして扱い、上位方策は「どのスキルをどの方向・目標で呼ぶか」だけを選ぶため、11 対 11 の問題が扱いやすくなる。

---

## 3. シミュレータ・学習実行基盤

| 基盤 | 役割・用途 | 主なツール / 設定 |
| --- | --- | --- |
| **SimSpark (`rcssserver3d`) 同期・高速モード** | 現行サーバーでの学習・評価。描画なし＋非リアルタイムで高速実行 | サーバー設定で `sync_mode` 有効化・リアルタイム待機無効化。モニターポート `3200` 経由でボール・選手の配置リセット（`ball` / `agent` コマンド） |
| **FatProxy** | 関節制御をスキップし `(proxy dash/kick ...)` で動かす戦術学習向けプロキシ | 本エージェントは `--fat-proxy`（F-18）を実装済み |
| **MuJoCo (`rcssservermj`)** | 次世代物理エンジンベースのサーバー。接触安定性・RL 向け高速実行（`sync_mode`＋非リアルタイム）に強い | Python / MuJoCo / Gymnasium ラッパー（`RobocupGym` 等）。Sim-to-Sim 転移の検証にも利用 |

---

## 4. 本リポジトリ（.NET 11 エージェント）への組み込みパターン

学習自体はエコシステムが豊富な **Python（`src/tools/`）** で回し、推論・実行は **既存の .NET 11 エージェント（`src/agents/Rcss3d.Agent`）** に載せるハイブリッド構成が最もクリーンです。

1. **パターン A（CMA-ES パラメータ最適化 — 最短で効果が出る）**
   - Python (`pycma`) が候補パラメータ（例: `WalkParameters` や `KickMotions` の JSON）を生成し、モニターポート `3200` で初期位置をリセットしながら `.NET` エージェントを実行して評価値を集計する。
   - 最適化したパラメータ JSON をそのまま `Rcss3d.Agent` に読み込ませるだけで試合に投入できる。
   - **実装済み（Issue #22）**: 学習は `make cmaes`、学習済みプリセットは `presets/cmaes/`。詳細は下記「4.1 CMA-ES 学習済みプリセット」。
2. **パターン B（PPO + ONNX スキル — 本格的な DRL スキル導入）**
   - Python (`gymnasium` + `stable-baselines3` / PyTorch) で歩行やドリブルの方策を学習し、`.onnx` ファイルへエクスポートする。
   - `Rcss3d.Agent` に `Microsoft.ML.OnnxRuntime` を追加し、`OnnxWalkSkill : ISkill` のように既存 `ISkill` 実装として差し込む（`SkillExecutor`・`SoccerDecisionMaker`・`JointSymmetry` はそのまま再利用可能）。
   - **実装済み（Issue #23）**: 学習は `src/tools/rl/`（`make rl-train`）、推論は `OnnxWalkSkill`（`--walk-onnx <path>`）。詳細は下記「5. PPO + ONNX 歩行パイプライン」。
3. **パターン C（FatProxy 上での戦術学習）**
   - `--fat-proxy` を有効にした複数エージェントを戦術評価ループで回し、フォーメーション係数（CMA-ES）または上位行動選択モデル（MARL → ONNX）を学習する。
   - **実装済み（Issue #24、CMA-ES 側）**: `src/tools/tactics/`（`make tactics-cmaes` / `make tactics-compare`）。詳細は下記「6. FatProxy 戦術・フォーメーション最適化」。

### 4.1 CMA-ES 学習済みプリセット（`presets/cmaes/`、type 0）

実サーバー（`rcssserver3d`、ロボット type 0）上の CMA-ES 本番最適化で改善が確認できた歩行・キックのパラメータを、type 0 既定値への部分上書き JSON として同梱している（`WalkParameters` / `KickParameters.ForRobotType` の既定値は type 0〜4 共通のスケーリング基準なので変更しない）。

```bash
make agent AGENT_ARGS="--soccer --walk-params presets/cmaes/walk_type0.json --kick-params presets/cmaes/kick_type0.json"
```

単体タスク評価（15 秒エピソード × 3 回、平均スコア）:

| タスク | 既定値 | 学習済み | 備考 |
| --- | --- | --- | --- |
| 歩行（`walk_type0.json`） | `1.548`（前進 `1.46–1.69 m`、転倒 0/3） | **`3.983`**（前進 `4.17–4.21 m`、転倒 0/3） | 移動距離 約 2.6 倍 |
| キック（`kick_type0.json`） | `0.444`（飛距離 `0.31–0.57 m`、転倒 0/3） | **`0.501`**（飛距離 `0.46–0.53 m`、横ずれ `≤ 0.013 m`、転倒 0/3） | +13%、ばらつき減 |
| 起き上がり | `-10.820`（安定 1/3） | `-10.989`（安定 1/3） | 改善なしのため**既定値を維持**（プリセットなし） |

3vs3 ベンチマーク（`make benchmark`、2×45 秒 × 4 試合、左右入れ替えあり、歩行＋キックのプリセット適用チーム vs 既定値チーム）:

| 指標 | プリセット適用 | 既定値 |
| --- | --- | --- |
| 戦績 / スコア | 0勝4分0敗（`0-0`） | — |
| 敵陣滞在率 | **`50.4%`** | `30.8%` |
| 平均ボール X | **`+0.53 m`**（プリセット側の攻撃方向） | — |
| 転倒 / 試合 | `7.00` | `6.75` |
| 強制移動 / 試合 | `0.25` | `0.00` |

- プリセットの読み込み・範囲検証は Python（`src/tools/cmaes/tests/test_cmaes_presets.py`）と .NET（`SkillParameterFilesTests`）の両方でテストしている。

---

## 5. PPO + ONNX 歩行パイプライン（`src/tools/rl/` ⇔ `OnnxWalkSkill`）

### 5.1 使い方

```bash
make server-fast                                        # 高速モードのサーバー
make rl-train RL_ARGS="--total-timesteps 200000 --export-onnx"   # 学習 → runs/rl/ppo/{model.zip,walk_policy.onnx}
make agent AGENT_ARGS="--soccer --walk-onnx runs/rl/ppo/walk_policy.onnx"   # .NET エージェントで推論
```

- `--walk-onnx` は `--walk` または `--soccer` と併用する（歩行を使うモードだけで意味がある）。FatProxy とは併用できない。指定すると `WalkSkill` の代わりに `OnnxWalkSkill` を使い、`SkillExecutor`・各意思決定器・`JointSymmetry` はそのまま。未指定なら従来動作。
- モデルが無い・壊れている・入出力が契約と違う場合は終了コード 2 で起動を拒否する。推論結果が非有限値なら直前の有効な行動を保持し、目標角は常に関節の可動範囲へクランプする。
- 学習は SB3 の `SymmetricPPO`（通常の PPO 更新のあと、左右鏡像の一致損失 `symmetry_weight × MSE(π(mirror(o)), mirror(π(o)))` を最小化）。`--symmetry-weight 0` で通常の PPO。

### 5.2 観測・行動の契約（Python ⇔ .NET）

単一の定義は `src/tools/rl/spec.py`（.NET 側は `OnnxWalkContract` / `OnnxWalkObservation`）。数値の一致は `src/tools/rl/contract.json`（`python src/tools/rl/spec.py` で再生成）を両言語のテストが検証する。ONNX の入力は `obs`（`[N, 43]`）、出力は `action`（`[N, 22]`、[-1, 1]）、すべて float32。

| 観測の範囲 | 内容 |
| --- | --- |
| 0..22 | 関節角 22（`hj1, hj2, laj1-4, raj1-4, llj1-6, rlj1-6` の順、論理座標、rad） |
| 22..25 / 25..28 | ジャイロ（deg/s × 0.01）/ 加速度（m/s² × 0.1）。サーバー胴体座標系 x = 右, y = 前, z = 上 |
| 28..34 / 34..40 | 左足 `lf` / 右足 `rf` の `FRP`（作用点 m × 10、力 N × 0.02）。接触なしは 0 |
| 40..43 | 速度指令 `(forward, sideways, turn)`（`WalkCommand` の [-1, 1] の比） |

行動は `目標角 = 中立姿勢 + 倍率 × 行動`（脚は起き上がりの中間姿勢、腕は歩行の構えが中立。±1 は首 20°・その他 30°）を可動範囲でクランプし、P 制御（ゲイン 0.4、速度上限 6 rad/s）で関節速度へ変換する。ボール相対位置は含めず、歩行センサーと速度指令に絞っている。

- **JointSymmetry**: 5 関節（`rlj2`/`rlj6`/`raj2`/`laj3`/`laj4`）の符号反転は通信境界だけで行う。.NET は `Communication/JointSymmetry.cs`、Python は `rl/agent_client.py`。`spec`・`env`・`symmetry`・`OnnxWalkSkill` は論理座標のみを扱う。
- **左右ミラー**: 論理座標では左右同名の関節は同じ値で鏡像姿勢になる（`Kinematics` の FK テストで確認）。例外は首ヨー `hj1`（符号反転）。センサーは x = 右 の鏡映（ジャイロ `(gx, -gy, -gz)`、加速度・足の点/力 `(-x, y, z)`、速度指令は sideways・turn を反転）。足のローカル座標系が胴体と同じ向き（x = 右）であることは実サーバー（`rcssserver3d`）で確認済み: 左右反転した姿勢の組（股・足首ロール ±8°）で、左右の足の `c.x`・`f.x` は常に同符号で、姿勢を反転すると両足とも符号が反転し、`mirror_observation` の予測と一致した（`c` は 0.01 m 刻みで量子化される）。

### 5.3 テスト用フィクスチャ

`src/agents/Rcss3d.Agent.Tests/Fixtures/*.onnx`（各数 KB）は `make rl-fixtures` で再生成する（乱数重みの極小モデル、常に 0.5 / NaN を返すモデル、出力次元が契約違反のモデル）。

### 5.4 学習済み方策プリセット（`presets/rl/walk_policy.onnx`、type 0）

```bash
make agent AGENT_ARGS="--walk-onnx presets/rl/walk_policy.onnx --walk 1 0 0"
```

- 学習条件: `make rl-train RL_ARGS="--total-timesteps 122880 --export-onnx"`（60 更新、対称性重み 1.0、CPU 約 160 fps、約 12.8 分）。`ep_rew_mean` は `-1.2 → +5.26`、`symmetry_loss` 約 `0.0057`。モデルは約 35 KB の MLP。
- 読み込み・契約・範囲・推論時間は Python（`src/tools/rl/tests/test_rl_preset.py`）と .NET（`OnnxWalkPresetTests`）でテストしている。.NET の推論は 1 サイクル平均約 `0.02 ms`（p99 約 `0.08 ms`）で、20 ms 予算に対して十分小さい。

実サーバーでの .NET 評価（15 秒エピソード、`score_walk`、type 0）:

| 条件 | 直立時間 | 前進 | 最大横ずれ | 転倒 |
| --- | --- | --- | --- | --- |
| ONNX 歩行 `--walk 1 0 0`（3 回） | `1.0–1.1 s` | `0.33–0.44 m` | `0.05–0.18 m` | 3/3 |
| ONNX 直立 `--walk 0 0 0`（1 回） | `3.0 s` | `0.41 m` | `0.19 m` | 1/1 |
| 参考: CMA-ES 歩行プリセット（1 回） | `15 s` | `4.18 m` | `0.09 m` | 0/1 |

- **現時点では歩行スキルとして実用にならない**。前方へ倒れ込んで速度報酬を稼ぐ方策に収束しており、Python の学習環境で同じ ONNX を評価しても 0.3–0.6 秒で転倒する。このため .NET 統合の不具合ではなく、方策そのもの（報酬設計と学習量）の問題である。
- 試合や歩行には引き続き CMA-ES プリセット（§4.1）を使う。このプリセットは、PPO → ONNX → .NET 推論のパイプラインが実モデルで通ることを確認する基準として残している。
- 改善の方向: 転倒ペナルティ・生存報酬・姿勢報酬の比重を上げて倒れ込みを割に合わなくする報酬の見直し、学習ステップ数の増加（数百万ステップ規模）。

---

## 6. FatProxy 戦術・フォーメーション最適化（`src/tools/tactics/` ⇔ `TacticsParameters`）

チーム戦術係数（`--tactics-params <json>`）を、`--fat-proxy` の 3vs3〜11vs11 自己対戦で CMA-ES 最適化する。依存は既存の `--group cmaes`（`cma`）のみ。

### 6.1 使い方
```bash
make agent-build && make server-fast     # 事前にエージェントのビルドとサーバー起動
make tactics-cmaes TACTICS_ARGS="--generations 10 --players 3 --duration 45 --opponent-mode selfplay --swap-sides"
make tactics-compare TACTICS_ARGS="--left-params runs/tactics/best_params.json --matches 4"   # 右未指定は既定値と対戦
make agent AGENT_ARGS="--soccer --fat-proxy --tactics-params runs/tactics/best_params.json"
```
- 成果物は `runs/tactics/`（`generations.jsonl` / `best_params.json` / `summary.json`、CMA-ES 側と同形式）。`compare --out report.json` で比較レポートを保存できる。
- `--opponent-mode fixed`（既定）は相手をベースライン固定、`selfplay` は世代の最良が相手に勝ち越したら相手を更新する（スコアは世代間で比較不能になる）。`--swap-sides` は左右入れ替え戦も行って平均する。
- `--no-fat-proxy` で通常モード（関節制御）、`--proxy-mode direct` で既存の外部 FatProxy（`--agent-port`）へ直結する。

### 6.2 探索する 16 パラメータ（`space.py`、`TacticsParameters.cs` と一致）
| グループ | キー（既定値 / 範囲） |
| --- | --- |
| 基準位置オフセット (m) | `defenderBaseXOffset` / `supporterBaseXOffset` / `forwardBaseXOffset`（0 / −3〜3） |
| ボール追従比率 | `defenderShiftX` 0.5, `defenderShiftY` 0.35, `supporterShiftX` 0.65, `supporterShiftY` 0.45, `forwardShiftX` 0.8, `forwardShiftY` 0.4（X は 0〜1.2、Y は 0〜1）、`goalkeeperShiftY` 0.1（0〜0.5） |
| チェイサー選出 | `fallenPenalty` 3.0（0〜10） |
| シュート・パス判定 | `laneBlockRadius` 0.8（0.2〜2.5）、`shotBlockCheckDistance` 4.0（1〜12）、`passMinDistance` 1.5（0.5〜5）、`passMaxDistance` 8.0（3〜15）、`passMinAdvance` 1.0（−2〜5） |

`decode` は `passMinDistance < passMaxDistance` を満たすよう補正する（.NET 側のクロス検証エラー防止）。

### 6.3 ビルトイン FatProxy ブリッジ（`fat_proxy.py`）
同梱の `rcssserver3d` には外部 FatProxy がないため、`FatProxyBridge` がエージェント接続ごとにサーバー（3100）へ中継し、`(proxy dash|kick ...)` だけを解釈して差し替える。
- `dash`（前後・左右は % [−100, 100]、旋回は胴体基準の目標方向 deg）: モニター（3200）の最新位置から 20 ms 後の姿勢を計算して `(agent ... (move x y z yaw))` を送る。
- `kick`（強さ [0, 10]、胴体基準の方向 deg、仰角 deg）: ボールが 0.6 m 以内でクールダウン外のときだけ `(ball (pos ...) (vel ...))` で初速を与える。右チームはチーム基準の向きを +180° してサーバー座標へ変換する。
- 簡易モデルであり物理的な歩行・キックの再現ではない。戦術係数の相対比較用で、実機の挙動とは差がある。
- 適応度（`evaluator.py`）は得点差を主軸に、平均ボール x・敵陣滞在率・ゴール接近度で 0-0 でも勾配を与える（左チーム視点、`FitnessWeights` で重み調整）。

---

## 7. 自動ベンチマーク・試合評価ランナー（`src/tools/benchmark/`）

戦術やスキルの改修前後・異なるバイナリや外部ベースコード（FCP / UT / Magma 等）を 11vs11（または任意人数）で複数試合自動対戦させ、勝率・得失点・敵陣滞在率・転倒回数・反則による強制移動回数を集計する（標準ライブラリのみ、モニターポート `3200` ベース）。

### 7.1 使い方
```bash
make agent-build && make server-fast
make benchmark BENCH_ARGS="--matches 5 --players 11 --half-duration 300"
make benchmark BENCH_ARGS="--left-args '--tactics-params runs/tactics/best_params.json' --matches 4 --players 3 --half-duration 45"
make benchmark BENCH_ARGS="--preset bench_preset.json --out-dir runs/benchmark"
```
- 既定では前後半（`--halves 2`）・奇数試合目で左右入れ替え（`--swap-sides`）を行い、すべて Team A 視点に正規化して `runs/benchmark/` へ `summary.json` / `matches.csv` / `summary.md` を出力する。
- 過去コミットのビルドや外部ベースコードは `--right-mode command --right-cmd "/path/to/bin --host {host} --port {port} --team {team} --unum {unum}"` や `--right-mode launch_script --right-cmd "/path/to/start.sh {host} {port} {team}"`、またはプリセット JSON（`left` / `right`）で指定できる。
