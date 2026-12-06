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

実サーバー（`rcssserver3d`、ロボット type 0）上の CMA-ES 本番最適化で改善が確認できた歩行・キック・起き上がりのパラメータを、type 0 既定値への部分上書き JSON として同梱している（`WalkParameters` / `KickParameters.ForRobotType` の既定値は type 0〜4 共通のスケーリング基準なので変更しない）。

```bash
make agent AGENT_ARGS="--soccer --walk-params presets/cmaes/walk_type0.json --kick-params presets/cmaes/kick_type0.json --getup-params presets/cmaes/getup_type0.json"
```

単体タスク評価（15 秒エピソード × 3 回、平均スコア）:

| タスク | 既定値 | 学習済み | 備考 |
| --- | --- | --- | --- |
| 歩行（`walk_type0.json`） | `1.548`（前進 `1.46–1.69 m`、転倒 0/3） | **`3.983`**（前進 `4.17–4.21 m`、転倒 0/3） | 移動距離 約 2.6 倍 |
| キック（`kick_type0.json`） | `0.444`（飛距離 `0.31–0.57 m`、転倒 0/3） | **`0.501`**（飛距離 `0.46–0.53 m`、横ずれ `≤ 0.013 m`、転倒 0/3） | +13%、ばらつき減 |
| 起き上がり | `-10.820`（安定 1/3） | `-10.989`（安定 1/3） | 初版では改善なし。Issue #49 の再学習で `getup_type0.json` を追加（下記） |

3vs3 ベンチマーク（`make benchmark`、2×45 秒 × 4 試合、左右入れ替えあり、歩行＋キックのプリセット適用チーム vs 既定値チーム）:

| 指標 | プリセット適用 | 既定値 |
| --- | --- | --- |
| 戦績 / スコア | 0勝4分0敗（`0-0`） | — |
| 敵陣滞在率 | **`50.4%`** | `30.8%` |
| 平均ボール X | **`+0.53 m`**（プリセット側の攻撃方向） | — |
| 転倒 / 試合 | `7.00` | `6.75` |
| 強制移動 / 試合 | `0.25` | `0.00` |

- プリセットの読み込み・範囲検証は Python（`src/tools/cmaes/tests/test_cmaes_presets.py`）と .NET（`SkillParameterFilesTests`）の両方でテストしている。

#### Issue #49 の再学習（個体数 11・上限 100 世代・IPOP 2 回・1 候補 3 試行・サーバー 4 台）

候補（各ランの分布の中心と最良の 1 個体）を同じ初期配置列で各 12 回再評価し（`make cmaes-reeval`、キック・起き上がりは初期位置 ±0.05 m・±5° のずらしあり）、旧プリセット・既定値を超えたものだけを採用した。

| タスク | 既定値 | 旧プリセット | 新候補の最高 | 判断 |
| --- | --- | --- | --- | --- |
| 歩行 | `1.550` | **`4.118`** | `3.943`（run 2 の中心） | 据え置き |
| キック | **`0.362`**（12/12 回蹴れた） | `0.293`（10/12） | `0.131`（最良の 1 個体） | 据え置き |
| 起き上がり（うつ伏せ） | `-1.876`（安定 8/12） | — | **`7.577 ± 0.197`**（安定 12/12、所要 `1.69 s`） | **`getup_type0.json` として採用** |

- 学習・再評価はうつ伏せのみ。仰向け（`--fall-test back`）でも 8 回ずつ比べ、プリセット `6.250 ± 0.385`（安定 8/8）、既定値 `-0.271`（安定 6/8）だった。
- 歩行の学習中の最良（`15.3`）は再評価で `2.66` にとどまり、再現しなかった（サーバー側の異常値と考えられる、原因は未特定）。学習中のスコアではなく再評価で採否を決める。

3vs3 ベンチマーク（2×45 秒 × 10 試合、左右入れ替えあり、プリセットを 1 つだけ変えた比較）:

| 比較（A vs B） | 戦績 | 敵陣滞在率 A / B | 平均ボール X（A 基準） | 転倒 / 試合 A / B |
| --- | --- | --- | --- | --- |
| 歩行のみ vs 既定値 | 0勝10分0敗 | **`56.4%`** / `32.0%` | **`+0.95 m`** | `6.30` / `4.10` |
| キックのみ vs 既定値 | 0勝10分0敗 | `41.6%` / `45.5%` | `-0.25 m` | `5.10` / `4.90` |
| 歩行＋キック＋起き上がり vs 歩行＋キック | 0勝10分0敗 | `33.3%` / `59.5%` | `-0.56 m` | `6.60` / `5.60` |

- 全試合 0-0。歩行のプリセットは試合でも敵陣滞在率を押し上げた（10 試合中 9 試合で 45% 以上）。
- キック・起き上がりのプリセットは試合では差が出なかった（試合ごとの敵陣滞在率は 1〜52% とばらつきが大きい。同じ起き上がり比較の 4 試合では `58.4%` / `33.1%` と逆の傾向だった）。起き上がりは単体評価の改善（安定 12/12、両方向）を根拠に採用している。
- 結果は `runs/benchmark/cmaes_*10/`（git 管理外）。

#### Issue #59 の評価方法の変更（再学習前）

上の表のキックのスコアは `--soccer`（ボールへ歩いて位置合わせしてから蹴る）で測ったもので、歩行・位置合わせのばらつきが混ざっていた。#59 で評価方法を次のように変えたため、上の表とは直接比べられない。

- **キック試験モード（`--kick-test <basic|power-shot|pass>`）**: `BasicDecisionMaker` が手を振らずに中腰（`KickMotions.StancePose`）で立ち、直立がサーバー時刻で `1.5 s`（`KickTestDelaySeconds`）続いたら指定のキックをその場で 1 回だけ蹴る。蹴る前に倒れたら起き上がって待ち時間を数え直す。`--soccer` / `--fat-proxy` / `--walk` / `--fall-test` とは併用できない。CMA-ES のキック評価は `--kick-test basic` で行う。
- **初期配置**: ボール `(0, 0)` に対し、ボールが胴体基準で右足の前（`SoccerDecisionMaker.KickBallOffset` = 前方 `0.17 m`・左 `-0.08 m`）に来るよう選手を `(-0.17, 0.08)`・向き `0°` に置く。
- **試行時間と打ち切り**: キックの `--episode-sec` 既定は `10 s`（歩行・起き上がりは `15 s`）。蹴った後に転倒しても打ち切らず、ボールが `0.5 s` 静止（移動 `0.01 m` 以内）するまで観測する（転倒で打ち切ると転がっている途中の位置で飛距離を測ってしまう）。蹴る前の転倒は従来どおり打ち切る。
- **`KickWeights`**: スコア = 飛距離（+x）− `lateral`（`1.0`）× 横ずれ − 転倒時 `fall` − 蹴れなかったとき `miss`（`1.0`）。`fall` を `2.0` → **`3.0`** に上げた（下記の実測で、蹴った直後の転倒から起き上がるまで約 5 s かかり、その間に歩行で 2〜3 m 進めるため）。蹴って倒れても短くしか飛ばないキックは、蹴らない（`-miss`）より低くなる。

実サーバー（高速モード、type 0、`--kick-test basic`、初期配置のずらしなし）での確認:

| 候補 | スコア（3 回平均） | 飛距離 | 横ずれ | 転倒 |
| --- | --- | --- | --- | --- |
| 既定値 | `0.246` | `3.28 m`（`1.9–4.7 m`） | `1.03 m`（右、`0.5–2.5 m`） | 2/3（別の 4 回では 4/4） |
| `kick_type0.json` | `-0.842` | `1.62 m` | `0.46 m` | 2/3 |

- 開始から約 `1.8 s` で蹴り、ボールは開始から `7.1–7.9 s` で止まる。
- 中腰からその場で蹴ると、既定値・プリセットとも多くの試行で蹴った直後に右へ倒れる（`--soccer` の歩行中のキックでは転倒 0/3 だった）。再学習では転倒しないキックの獲得が主な課題になる。
- 起き上がりは試行ごとにうつ伏せ・仰向けを交互に評価する（下記 4.2）。`getup_type0.json` は新しいサーバーで 4 回（各方向 2 回）とも安定し、うつ伏せ `7.71–7.73`・仰向け `5.71–6.03` だった。

### 4.2 評価ノイズ対策・並列評価・再評価（Issue #49）

上の初版プリセットは 1 候補 1 試行・約 100 評価で探索しており、評価ノイズと探索予算の不足が課題だった。`make cmaes` には次のオプションがある（既定値はすべて従来どおりの動作）。

| オプション | 内容 |
| --- | --- |
| `--episodes-per-eval N` | 1 候補を N 回試行した平均スコアで評価する。起き上がりは試行ごとに転倒方向（`--fall-test front` / `back`）を交互に切り替える（#59）ので、両方向を同数ずつ評価できる **偶数を推奨**（開始方向はシードの偶奇で決まり、同じ世代の候補は同じ方向列で評価される） |
| `--start-noise-xy M` / `--start-noise-yaw D` | 試行ごとに選手の初期位置（x・y 各 ±M m）と向き（±D°）をずらす（ボールは動かさない）。同じ世代の候補は同じずらし方（同じシード）で評価する |
| `--stagnation-metric mean` | 停滞判定を世代内の最良ではなく世代平均で行う（単発の高スコアに引きずられない） |
| `--min-sigma S` | σ が S 未満になったら収束として打ち切る |
| `--confirm-evals N`（#59） | 世代最良がそれまでの最良を上回ったら、確認用の別シード（全候補で共通）でその場で N 回再評価し、平均が最良を上回ったときだけ `best_params.json` を更新する。ベースライン（既定値）も同じシードで N 回確認し、その平均を比較の基準にする。`generations.jsonl` に `confirm` イベント（再評価のスコア・平均・採否）を記録する。既定 `0`（無効、従来どおり世代内の 1 評価で更新） |
| `--servers N` | 高速モードのコンテナを N 台起動して世代内の候補を並列に評価する（`make server-fast` は不要、ポートは `3110+i` / `3210+i`）。試行が失敗したらそのコンテナを作り直してやり直す（`--episode-retries`、既定 2 回）。配置反映後の観測が実時間で `episode_sec × 2 + 30` 秒を超えた試行も失敗として扱う（フレームは届き続けるのにシミュレーション時刻が `episode_sec` まで進まず、ハングすることがあるため。原因は未特定で、ログの `sim elapsed` / `server time` / `play mode` で追う） |

```bash
make cmaes CMAES_ARGS="--task kick --type 0 --popsize 11 --generations 100 --restarts 2 \
  --episodes-per-eval 3 --start-noise-xy 0.05 --start-noise-yaw 5 --confirm-evals 3 \
  --stagnation-gens 15 --stagnation-metric mean --min-sigma 0.01 --servers 4 --output-dir runs/cmaes/kick"
```

- **あり得ない観測（外れ値）の検出（#59）**: 試行ごとに、サンプル間の選手の水平速度（上限 `5 m/s`）・ボールの水平速度（上限 `30 m/s`）・時刻が進まないサンプル間の移動（`0.3 m` 超）・試行全体の選手の平均水平速度（`1 s` 以上観測したとき、上限 `1.5 m/s`）を調べ（`AnomalyLimits`）、物理的にあり得なければ採点せずにやり直す（最大 2 回）。やり直しても外れ値の試行は平均から除外し、全試行が外れ値の候補は最低スコア（`-1e6`）にする。外れ値の観測列は `<output-dir>/anomalies/`（`make cmaes-reeval` は結果 JSON と同じディレクトリの `anomalies/`）へ JSON で保存する（理由・パラメータ・初期配置・全サンプル）。#49 の歩行で学習中だけ `15.3` が出た現象の原因調査に使う。
- **サーバー時刻の停止対策（#59）**: 高速モードの `rcssserver3d` は累積時刻が `RuleHalfTime`（`24 h`）に達すると `BeforeKickOff` で時刻が止まる（長時間学習の約 1.5 時間後に発生し、`t = 0.0` 固定のまま歩き続けて `11〜15 m` の偽スコアが出ていた）。実機で `(time 0)` を送ると時刻が戻り、続く `PlayOn` で再び進むことを確認したため、`MonitorEpisodeRunner` は毎エピソード開始時に `MonitorClient.set_time(0.0)` → `PlayOn` の順で送る。保険として、配置反映後に `30` フレーム以上かつ実時間 `2 s` 以上サーバー時刻が進まなければ `RuntimeError`（止まった時刻・試合状態つき）にして `RecoveringRunner` のサーバー再起動・再試行へ回し、`detect_anomaly` も時刻が進まないまま動いた試行（積算 `0.3 m` 超、または開始から終了まで時刻不変）を外れ値にする。
- 出力（`--output-dir`）: `generations.jsonl`（世代ごとの最良・平均・標準偏差・σ・累積評価回数・分布の中心）、`curve.csv`（学習曲線の作図用）、`best_params.json`（探索中の最良の 1 個体）、`mean_params_run<r>.json`（ラン r の CMA-ES 分布の中心）、`summary.json`。
- 評価ノイズが大きいと最良の 1 個体は運よく高く出た候補になりやすい。採用候補は `best_params.json` と `mean_params_run<r>.json` の両方を再評価して選ぶ。

候補の再評価（`make cmaes-reeval`）は、全候補を同じシード列（同じ初期配置列）で各 N 回試行し、平均・標準偏差・範囲と、最初の候補（基準）との対応のある差を出す。差の平均が標準誤差の 2 倍を超えた候補に `*` が付く。

```bash
make cmaes-reeval CMAES_ARGS="--task kick --type 0 --episodes 10 --start-noise-xy 0.05 --start-noise-yaw 5 --servers 4 \
  --candidate default --candidate preset=presets/cmaes/kick_type0.json --candidate mean=runs/cmaes/kick/mean_params_run0.json"
```

---

## 5. PPO + ONNX 歩行パイプライン（`src/tools/rl/` ⇔ `OnnxWalkSkill`）

### 5.1 使い方

```bash
make server-fast                                        # 高速モードのサーバー
make rl-train RL_ARGS="--total-timesteps 200000 --export-onnx"   # 学習 → runs/rl/ppo/{model.zip,walk_policy.onnx}
make rl-eval RL_ARGS="--policy runs/rl/ppo/walk_policy.onnx --episodes 5 --command 1 0 0"   # Python 環境で実機評価
make agent AGENT_ARGS="--soccer --walk-onnx runs/rl/ppo/walk_policy.onnx"   # .NET エージェントで推論
```

カリキュラム学習の例（フェーズ 1: 前進のみ → フェーズ 2: 全方位で継続学習）:

```bash
make rl-train RL_ARGS="--command-mode forward --total-timesteps 245760 --log-std-init -0.9 --checkpoint-freq 81920"
make rl-train RL_ARGS="--command-mode omni --resume runs/rl/ppo/model.zip --total-timesteps 1000000 --export-onnx"
```

| `rl-train` の主なオプション | 内容 |
| --- | --- |
| `--command-mode forward\|omni` | 速度指令の生成。`forward` は前進のみ（forward ∈ [0.4, 1.0]、横・旋回 0）、`omni` は全方位ランダム（既定） |
| `--resume <model.zip>` | 保存済み `SymmetricPPO` から継続学習（通算ステップ数を引き継ぐ。`n_steps`・`batch_size`・学習率は保存値を使い、`--ent-coef` と対称性設定だけ上書き） |
| `--checkpoint-freq <steps>` | 通算 `steps` ごとに `<save-dir>/checkpoints/model_<steps>.zip` を保存（0 で無効） |
| `--log-std-init <float>` | 行動分布の初期 log 標準偏差（既定 `-1.0` = std 約 0.37。新規学習時のみ有効）。22 関節の連続制御で std = 1.0 のままだと探索ノイズだけで転倒するため下げている |
| `--ent-coef <float>` | エントロピー係数（既定 `0.0`） |
| `--lr` / `--learning-rate`, `--n-steps`, `--batch-size` | PPO のハイパーパラメータ |
| `--num-envs <N>` | 並列環境数（既定 `1`）。2 以上で `SubprocVecEnv` を使い、環境 i はポート `agent-port + i` / `monitor-port + i` へ接続する |
| `--spawn-servers` / `--docker-image <image>` | `N` 台の高速 `rcssserver3d` コンテナ（`rcss3d-rl-<i>`）を自動起動・疎通待機し、終了時（例外・Ctrl+C 含む）に `docker rm -f` する |

並列学習の例（`make server-fast` は不要）: `make rl-train RL_ARGS="--num-envs 4 --spawn-servers --total-timesteps 1000000 --export-onnx"`。
1 回の PPO 更新は `n_steps × num_envs` ステップ分のロールアウトになるため、`num_envs` を増やすときは `--n-steps` を `2048 / num_envs` 程度に下げると更新頻度を従来に揃えられる（`batch_size` はロールアウト長の約数にする）。

- `rl-eval`（`src/tools/rl/eval_policy.py`）は `.onnx`（onnxruntime）または `.zip`（`SymmetricPPO`）を `Rcss3dWalkEnv` 上で `--episodes` 回（既定 15 秒エピソード）実行し、直立時間・前進距離（開始時の向き基準）・最大横ブレ・転倒回数・平均報酬を表と JSON（`--json <path>` で保存）で出力する。`--command` 省略時は `--command-mode` で指令を生成する。
- 報酬（`env.py` の `RewardWeights`）: 生存ボーナス＋直立姿勢（胴体高さ × 鉛直度）＋**直立時のみ**の速度追従（ガウス型。移動指令時は v = 0 の値を差し引いて正規化する 0 シフト方式で、静止では 0）＋旋回追従＋移動指令中の片足支持ボーナス − 胴体の傾き − 行動変化量 `||a_t − a_{t−1}||²`。転倒時は終端罰則。直立ゲート（胴体高さ `upright_z` 以上かつ加速度の鉛直成分 `min_upright_acc_z` 以上）で、倒れ込みながら速度報酬を稼ぐ局所解を塞ぐ。

- `--walk-onnx` は `--walk` または `--soccer` と併用する（歩行を使うモードだけで意味がある）。FatProxy とは併用できない。指定すると `WalkSkill` の代わりに `OnnxWalkSkill` を使い、`SkillExecutor`・各意思決定器・`JointSymmetry` はそのまま。未指定なら従来動作。
- モデルが無い・壊れている・入出力が契約と違う場合は終了コード 2 で起動を拒否する。推論結果が非有限値なら直前の有効な行動を保持し、目標角は常に関節の可動範囲へクランプする。
- 学習は SB3 の `SymmetricPPO`（通常の PPO 更新のあと、左右鏡像の一致損失 `symmetry_weight × MSE(π(mirror(o)), mirror(π(o)))` を最小化）。`--symmetry-weight 0` で通常の PPO。

### 5.2 観測・行動の契約（Python ⇔ .NET）

単一の定義は `src/tools/rl/spec.py`（.NET 側は `OnnxWalkContract` / `OnnxWalkObservation`）。数値の一致は `src/tools/rl/contract.json`（`python src/tools/rl/spec.py` で再生成）を両言語のテストが検証する。ONNX の入力は `obs`（`[N, 45]`）、出力は `action`（`[N, 22]`、[-1, 1]）、すべて float32。

| 観測の範囲 | 内容 |
| --- | --- |
| 0..22 | 関節角 22（`hj1, hj2, laj1-4, raj1-4, llj1-6, rlj1-6` の順、論理座標、rad） |
| 22..25 / 25..28 | ジャイロ（deg/s × 0.01）/ 加速度（m/s² × 0.1）。サーバー胴体座標系 x = 右, y = 前, z = 上 |
| 28..34 / 34..40 | 左足 `lf` / 右足 `rf` の `FRP`（作用点 m × 10、力 N × 0.02）。接触なしは 0 |
| 40..43 | 速度指令 `(forward, sideways, turn)`（`WalkCommand` の [-1, 1] の比） |
| 43..45 | 歩行位相クロック `(sin 2πφ, cos 2πφ)`。φ ∈ [0, 1) は 2 ステップ（1 歩行周期）の位相で、前半が左支持・右遊脚 |

行動は `目標角 = 中立姿勢 + 倍率 × 行動`（脚は起き上がりの中間姿勢、腕は歩行の構えが中立。±1 は首 20°・その他 30°）を可動範囲でクランプし、P 制御（ゲイン 0.4、速度上限 6 rad/s）で関節速度へ変換する。ボール相対位置は含めず、歩行センサーと速度指令に絞っている。

- **残差学習（`base_mode`）**: ONNX の `metadata_props` に `base_mode`（`neutral` | `ik_walk`、無ければ `neutral`）を埋め込む（`export_onnx.py --base-mode`、`train_ppo.py --base-mode` が自動で設定）。`ik_walk` は `目標角 = 解析的 IK 歩行の目標角 + 倍率 × 行動`（±1 は首 10°・その他 15°）で、Python は `rl/ik_walk_base.py`（.NET `WalkSkill` の移植。`--walk-params presets/cmaes/walk_type0.json` で CMA-ES 済みパラメータを使える）、.NET は `OnnxWalkSkill` が `WalkSkill`（`--walk-params` があればそのパラメータ）をベースに自動で残差推論する。`eval_policy.py` も `--base-mode` 省略時はメタデータから判別する。
- **位相の求め方**: `ik_walk` は IK 歩行の周期位相（`WalkSkill.CurrentCyclePhase`、起動中は 0）。`neutral` はエピソード開始（.NET は `Reset` 後最初の実行）からの経過時間 / 0.52 s。
- **報酬（追加分）**: 移動指令中・直立中に位相どおりの足だけが接地（`sin 2πφ > 0.2` で左のみ、`< -0.2` で右のみ）していれば `phase_contact_bonus`（0.15）、`ik_walk` では残差の大きさ `-0.01 × ||a||²`。

- **JointSymmetry**: 5 関節（`rlj2`/`rlj6`/`raj2`/`laj3`/`laj4`）の符号反転は通信境界だけで行う。.NET は `Communication/JointSymmetry.cs`、Python は `rl/agent_client.py`。`spec`・`env`・`symmetry`・`OnnxWalkSkill` は論理座標のみを扱う。
- **左右ミラー**: 論理座標では左右同名の関節は同じ値で鏡像姿勢になる（`Kinematics` の FK テストで確認）。例外は首ヨー `hj1`（符号反転）。センサーは x = 右 の鏡映（ジャイロ `(gx, -gy, -gz)`、加速度・足の点/力 `(-x, y, z)`、速度指令は sideways・turn を反転）。位相クロックは半周期シフト `(-sin, -cos)`。足のローカル座標系が胴体と同じ向き（x = 右）であることは実サーバー（`rcssserver3d`）で確認済み: 左右反転した姿勢の組（股・足首ロール ±8°）で、左右の足の `c.x`・`f.x` は常に同符号で、姿勢を反転すると両足とも符号が反転し、`mirror_observation` の予測と一致した（`c` は 0.01 m 刻みで量子化される）。

### 5.3 テスト用フィクスチャ

`src/agents/Rcss3d.Agent.Tests/Fixtures/*.onnx`（各数 KB）は `make rl-fixtures` で再生成する（乱数重みの極小モデル、常に 0.5 / NaN を返すモデル、出力次元が契約違反のモデル、常に 0 を返す `base_mode = ik_walk` の残差モデル `walk_policy_residual_zero.onnx`）。

### 5.4 学習済み方策プリセット（`presets/rl/walk_policy.onnx`、type 0）

```bash
make agent AGENT_ARGS="--walk-onnx presets/rl/walk_policy.onnx --walk-params presets/cmaes/walk_type0.json --walk 1 0 0"
```

- 方式: **位相クロック（45 次元観測）＋残差 RL（`base_mode = ik_walk`）**。CMA-ES 最適化済み解析 IK 歩行（`presets/cmaes/walk_type0.json`）をベースに、PPO が ±15°（首 ±10°）の残差角を学習する。ONNX の `metadata_props["base_mode"] = "ik_walk"` により、.NET `OnnxWalkSkill` / `eval_policy.py` が自動で残差推論に切り替わる。
- 学習条件: `make rl-train RL_ARGS="--num-envs 4 --spawn-servers --n-steps 512 --total-timesteps 262144 --base-mode ik_walk --walk-params presets/cmaes/walk_type0.json --command-mode forward --symmetry-weight 0.5 --log-std-init -2.0 --checkpoint-freq 65536 --export-onnx"`（4 並列 Docker コンテナ、128 更新、CPU 約 1,877 fps、約 2.3 分）。
- 報酬設計: 直立ゲート付きの 0 シフト速度追従報酬（v = 0 で 0）、生存 0.4、姿勢 0.3、転倒ペナルティ −30、片足支持ボーナス 0.25、位相連動交互接地ボーナス 0.15、行動平滑化ペナルティ、残差 L2 ペナルティ −0.01。初期探索ノイズを `--log-std-init -2.0`（std ≈ 0.135、残差約 ±2°）に抑えて安定ベースから探索を開始している。
- 読み込み・契約・範囲・推論時間は Python（`src/tools/rl/tests/test_rl_preset.py`）と .NET（`OnnxWalkPresetTests`）でテストしている。

実サーバーでの評価（`make rl-eval`、15 秒エピソード × 5 回、type 0）:

| 条件 | 直立時間 | 前進 | 最大横ブレ | 転倒 |
| --- | --- | --- | --- | --- |
| **ONNX 残差歩行** `--command 1 0 0`（5 回） | `15.00 s`（全 5 回完走） | 平均 **`6.02 m`**（`5.95–6.13 m`、約 0.40 m/s） | `1.15 m` | 0/5 |
| 比較: CMA-ES 解析 IK ベース単体（残差ゼロ、5 回） | `15.00 s`（全 5 回完走） | 平均 `4.14 m`（`4.08–4.16 m`、約 0.28 m/s） | `0.18 m` | 0/5 |
| ONNX 残差歩行 `--command 0 0 0`（3 回） | `15.00 s`（全 3 回完走） | 平均 `+0.89 m` | `0.45 m` | 0/3 |
| 参考: 旧プリセット（PR #41、中立姿勢ベース、5 回） | `15.00 s` | 平均 `+0.12 m` | `0.57 m` | 0/5 |
| 参考: 初版プリセット（PR #40、.NET 評価 3 回） | `1.0–1.1 s` | `0.33–0.44 m` | `0.05–0.18 m` | 3/3 |

- 位相クロック＋残差 RL により、**15 秒間無転倒（0/5）を維持したまま前進距離 6.02 m（CMA-ES 単体 4.14 m 比 +45%）** を達成し、実戦水準の高速歩行に到達した。
- 今後の展開: 現在は `--command-mode forward` で学習しているため、`--command 0 0 0` でわずかに前進ドリフト（+0.89 m）し、前進時の横ブレも CMA-ES 単体より大きい（最大 1.15 m）。横ブレ抑制の報酬調整や `--command-mode omni` での全方位継続学習（`--resume`）でさらに改善できる。

---

## 6. FatProxy 戦術・フォーメーション最適化（`src/tools/tactics/` ⇔ `TacticsParameters`）

チーム戦術係数（`--tactics-params <json>`）を、`--fat-proxy` の 3vs3〜11vs11 自己対戦で CMA-ES 最適化する。依存は既存の `--group cmaes`（`cma`）のみ。

### 6.1 使い方
```bash
make agent-build && make server-fast     # サーバーを起動したまま別ターミナルで以下を実行
make tactics-compare TACTICS_ARGS="--players 3 --duration 10 --matches 6 --out runs/tactics/smoke.json"
make tactics-cmaes TACTICS_ARGS="--generations 10 --players 3 --duration 45 --opponent-mode selfplay --swap-sides"
make server-fast-detached               # 長時間学習: バックグラウンドで起動し、落ちたら自動で作り直す
make tactics-cmaes TACTICS_ARGS="--generations 12 --players 3 --duration 30 --swap-sides --repeats 2 --restart-server-cmd 'make server-fast-detached'"
make tactics-compare TACTICS_ARGS="--left-params runs/tactics/best_params.json --matches 4"   # 右未指定は既定値と対戦
make agent AGENT_ARGS="--soccer --tactics-params runs/tactics/best_params.json"
```
- 学習前に既定値同士の 3 対 3 を連続実行し、`compare --out` の試合別 `elapsed_sim_time` と `samples` で試合時間とボール位置の観測数を確認する。戦術ツールは試合ごとに選手を接続し直す。別のツールで使用したサーバーは、チーム名と左右の割り当てを初期化するため再起動する。
- 試合中にモニターとの接続が切れるか、シミュレーション時刻が進まなくなった場合は、その試合の途中経過を適応度に使わず処理を終了する。
- `rcssserver3d` は選手の切断時に反則判定（`SoccerRuleAspect::AnalyseChargingFouls`）で segfault することがあり、3 対 3 で約 170 試合に 1 回落ちた。長時間の学習では `--restart-server-cmd 'make server-fast-detached'` を付け、試合やサーバーの作り直しが失敗したら、作り直して同じ試合を最初からやり直す（`--match-retries`、既定 2 回。`--restart-server-cmd` なしでは指定できない）。サーバーはこのコマンドで起動しておく。
- 世代ごとに `checkpoint.pkl` を保存する。処理が止まった場合は同じ引数に `--resume` を付けると、中断した世代の最初から再開する。個体数・σ0・シード・対戦方式・`--repeats`・試合条件（人数・試合時間・FatProxy の有無）・ベースライン（`--init-params`）が異なると拒否し、チェックポイントより後に書かれた `generations.jsonl` の行と `best_params.json` はチェックポイント時点へ戻す。
- 試合ごとの適応度のばらつきが大きい（同じパラメータ同士でも 1 試合で −0.1〜3.0）。`--repeats N` で 1 評価あたりの対戦を N 回（`--swap-sides` なら 2N 試合）に増やして平均する。
- 成果物は `runs/tactics/`（`generations.jsonl` / `best_params.json` / `summary.json`、CMA-ES 側と同形式）。
- `--opponent-mode fixed`（既定）は相手をベースライン固定、`selfplay` は世代の最良が相手に勝ち越したら相手を更新する（スコアは世代間で比較不能になる）。`--swap-sides` は左右入れ替え戦も行って平均する。
- `--no-fat-proxy` で通常モード（関節制御）、`--proxy-mode direct` で既存の外部 FatProxy（`--agent-port`）へ直結する。

### 6.2 探索する 18 パラメータ（`space.py`、`TacticsParameters.cs` と一致）
| グループ | キー（既定値 / 範囲） |
| --- | --- |
| 基準位置オフセット (m) | `defenderBaseXOffset` / `supporterBaseXOffset` / `forwardBaseXOffset`（0 / −3〜3） |
| ボール追従比率 | `defenderShiftX` 0.5, `defenderShiftY` 0.35, `supporterShiftX` 0.65, `supporterShiftY` 0.45, `forwardShiftX` 0.8, `forwardShiftY` 0.4（X は 0〜1.2、Y は 0〜1）、`goalkeeperShiftY` 0.1（0〜0.5） |
| チェイサー選出 | `fallenPenalty` 3.0（0〜10） |
| シュート・パス判定 | `laneBlockRadius` 0.8（0.2〜2.5）、`shotBlockCheckDistance` 4.0（1〜12）、`passMinDistance` 1.5（0.5〜5）、`passMaxDistance` 8.0（3〜15）、`passMinAdvance` 1.0（−2〜5） |
| シュート射程・ドリブル進路 (m) | `shootMaxDistance` 8.0（2〜20）、`dribbleLookAhead` 2.0（0.5〜6） |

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
