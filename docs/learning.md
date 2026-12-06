# 機械学習・最適化ガイド（全体像と仕組み）

本リポジトリ（`neko3cs/rcss3d`）で取り組んでいる **CMA-ES・PPO・残差強化学習・ONNX・FatProxy** の全体像と仕組みをまとめたガイドです。  
各手法のコマンド・パラメータ・実験結果の詳細は [`docs/learning/`](./learning/) 配下の個別ドキュメントに分離しています。

---

## 1. 全体の学習フローチャート

本リポジトリでは、**学習・最適化は Python（`src/tools/`）** で回し、**試合中の推論・実行は C# エージェント（`src/agents/Rcss3d.Agent`）** に載せるハイブリッド構成を採っています。

```mermaid
flowchart TD
    subgraph Base["0. 人間が書いたベース実装（C#）"]
        Code["WalkParameters / KickParameters / GetUpParameters<br/>TacticsParameters（既定の計算式・キーフレーム）"]
    end

    subgraph Step1["1. 基本動作の最適化（CMA-ES / 高速サーバー）"]
        CMAES["make cmaes<br/>歩行・キック・起き上がりを世代交代で探索"]
        CmaesJson["presets/cmaes/*.json<br/>walk_type0 / kick_type0 / getup_type0"]
        CMAES --> CmaesJson
    end

    subgraph Step2["2. 歩行の神経回路化（PPO ＋ 残差RL / 高速サーバー）"]
        PPO["make rl-train<br/>左右鏡映 SymmetricPPO ＋ 位相クロック"]
        ONNX["presets/rl/walk_policy.onnx<br/>計算グラフ ＋ 学習済みの重み"]
        PPO --> ONNX
    end

    subgraph Step3["3. 戦術係数の最適化（FatProxy ＋ CMA-ES）"]
        Fat["make tactics-cmaes<br/>関節制御を省略した 3vs3 紅白戦"]
        TacJson["runs/tactics/best_params.json<br/>18 個の戦術パラメータ"]
        Fat --> TacJson
    end

    subgraph Eval["4. 実機評価・試合投入"]
        Bench["make benchmark<br/>自動対戦・勝率・敵陣滞在率を比較"]
        Match["make agent / make team / make match-11v11<br/>起動オプションで学習成果を差し替え"]
        Bench --> Match
    end

    Code --> CMAES
    CmaesJson -- "残差RLの土台として使用" --> PPO
    Code --> Fat

    CmaesJson -- "--walk-params / --kick-params / --getup-params" --> Bench
    ONNX -- "--walk-onnx" --> Bench
    TacJson -- "--tactics-params" --> Bench
```

### 一言でいう役割分担

| 手法・要素 | ひとことで言うと | 担当している対象 | 詳細メモ |
| --- | --- | --- | --- |
| **CMA-ES** | 多数の設定値候補を競わせて生き残らせる「**オーディション**」 | 歩行・キック・起き上がりの数値パラメータ、戦術 18 係数 | [cmaes.md](./learning/cmaes.md) |
| **PPO** | 20ms ごとの失敗・成功から神経回路を直す「**個人レッスン**」 | 毎サイクルの関節微調整（バランス維持・高速化） | [ppo-onnx.md](./learning/ppo-onnx.md) |
| **残差 RL** | 従来の計算式（土台）＋ AI の微調整の「**二人三脚**」 | 解析的 IK 歩行の上に ±15° の補正を重ねる仕組み | [ppo-onnx.md](./learning/ppo-onnx.md) |
| **ONNX** | Python で育てた脳みそを C# へ運ぶ「**共通カートリッジ**」 | 学習済みモデルファイル（`walk_policy.onnx`） | [ppo-onnx.md](./learning/ppo-onnx.md) |
| **FatProxy** | 転倒や関節計算を省いた超高速の「**戦術用紅白戦**」 | 18 個の戦術パラメータ（パス・シュート・陣形）探索 | [tactics-fatproxy.md](./learning/tactics-fatproxy.md) |
| **Benchmark** | 学習前後を同じ条件で自動対戦させる「**実力テスト**」 | 3vs3 / 11vs11 の自動 A/B 比較 | [benchmark.md](./learning/benchmark.md) |

---

## 2. アルゴリズムと仕組みのわかりやすい解説

### 2.1 CMA-ES と PPO は何が違うのか？

どちらも「スコアが上がるように数値を良くする」仕組みですが、**何を見て・どう数値を更新するか**が根本的に異なります。

| 比較項目 | CMA-ES（進化戦略） | PPO（深層強化学習） |
| --- | --- | --- |
| **見ているデータ** | 1 試行（10〜15 秒）が終わった後の**総合スコア 1 個だけ** | **20ms ごとの全コマ**のセンサー・行動・報酬 |
| **更新のやり方** | 微分なし。優秀だった上位候補の方向へ探索分布（平均と散らばり）を動かす | 微分あり（誤差逆伝播法）。良い行動の確率が上がるよう神経回路の重みを書き換える |
| **最適化する対象** | 人間が書いた計算式に渡す**設定パラメータ（十数〜数十個）** | センサーから行動を直接出す**ニューラルネットワークの重み（数万個）** |
| **得意なこと** | `if` 文や物理計算がブラックボックスでも動く。収束が速い | 「傾いたら踏ん張る」といった**毎サイクルの反射的バランス制御** |

- **CMA-ES** は `WalkSkill` や `KeyframeSkill` といった既存プログラムの「ツマミ（歩幅・周期・角度）」を最適化します。
- **PPO** は LLM（大規模言語モデル）の学習と同じくニューラルネットワークの重みを勾配法で更新します。扱う対象が「単語」ではなく「ロボットのセンサー 45 個と関節 22 個」である点が異なります。

---

### 2.2 残差 RL・位相クロック・左右鏡映は何をしているか？

PPO でゼロから二足歩行を学ばせようとすると、最初はランダムに手足を動かすため立った瞬間に転んでしまい、まともに歩けるようになるまで膨大な時間がかかります（初期の中立姿勢ベース実験では 1 秒で転倒していました）。そこで次の 3 つの工夫を入れています。

1. **残差 RL（Residual RL：`base_mode = ik_walk`）**
   - ゼロから角度を出力する代わりに、**CMA-ES で鍛えた解析的 IK 歩行（`WalkSkill`）をベース**にして、PPO はそこへの**微調整（残差：首 ±10°、その他 ±15°）だけ**を出力します。
   - 仮に ONNX の出力が `0` だけでもベースの IK 歩行が転ばずに歩くため、安全で安定した状態から一気に速度を伸ばせます。
2. **位相クロック（Phase Clock）**
   - 「今、1 歩のリズム（左脚支持 → 右脚支持）のどの拍子にいるか」を `(sin 2πφ, cos 2πφ)` として観測の末尾に混ぜて渡します。
   - 現在の関節角だけでは「足を前に振り出している最中か、戻している最中か」の区別がつきにくいため、頭の中のメトロノームとして機能します。
3. **左右鏡映（`SymmetricPPO` / Mirroring）**
   - ロボットの体は左右対称なので、学習時の PPO 更新に加えて「左右を反転した観測を入れたら、出力も左右反転したものと一致するようにする」損失（`symmetry_weight`）を加えます。
   - 片足だけ変な癖がつくのを防ぎ、真っ直ぐ綺麗に歩くフォームを効率よく学習できます。

> **Note（`JointSymmetry` との違い）**: RCSS3D サーバー側の都合で `rlj2` / `rlj6` / `raj2` / `laj3` / `laj4` の 5 関節だけ回転軸の符号が反転しています。この 5 関節の符号補正は通信層（C# の `JointSymmetry.cs`・Python の `agent_client.py`）だけで吸収しており、モデルや RL 環境の内部はすべて左右対称な論理座標で統一しています。

---

### 2.3 ONNX の中身とエージェント内（20ms ループ）での動き

`.onnx` ファイルの中身は、LLM と同じように **「計算グラフ（四則演算の順番）」＋「学習で決まった小数の重み配列」** が詰まったバイナリファイルです。ただし規模がまったく異なり、モデルサイズは非常に小さく CPU でも 1 ミリ秒未満で推論できます。

試合やテストで `--walk-onnx` を指定すると、C# 側では `WalkSkill` の代わりに `OnnxWalkSkill` が選ばれ、20ms ごとに次の 3 ステップが走ります（残差モード時）。

```mermaid
flowchart LR
    Obs["サーバーからのセンサー値<br/>関節22・ジャイロ3・加速度3・足圧12<br/>＋ 速度指令3 ＋ 位相クロック2 ＝ 45次元"]
    Base["① C# WalkSkill（解析IK）<br/>walk_type0.json を使って<br/>基本の目標角度を計算"]
    Infer["② ONNX Runtime 推論<br/>walk_policy.onnx に 45 次元を入力<br/>22 関節の補正比率 [-1, 1] を出力"]
    Add["③ 合体（残差加算）<br/>基本角度 ＋（15° × 補正比率）<br/>可動範囲でクランプ → P制御で送信"]

    Obs --> Base
    Obs --> Infer
    Base --> Add
    Infer --> Add
```

---

### 2.4 通常モード / 高速モード / FatProxy の違いと大会規定

学習・評価・本番では、目的に応じて 3 種類の動かし方を使い分けます。

| 実行モード | 物理・関節制御 | 時間進行 | 主な用途 |
| --- | --- | --- | --- |
| **通常モード**（`make server`） | フル物理・20ms 関節制御 | リアルタイム（1 秒 = 1 秒） | 目視確認（RoboViz）、本番想定の試合 |
| **高速モード**（`make server-fast` / `sync_mode`） | フル物理・20ms 関節制御 | 非リアルタイム（CPU 全速力） | CMA-ES（歩行・キック・起き上がり）、PPO 歩行学習、自動ベンチマーク |
| **FatProxy**（`--fat-proxy` + `fat_proxy.py`） | 関節制御を省略し `(proxy dash/kick)` で移動・蹴球 | 非リアルタイム（CPU 全速力） | 転倒を切り離した 3vs3〜11vs11 の戦術係数最適化 |

#### 公式大会レギュレーションとの関係（なぜ ONNX 化するか）
RoboCup 3D シミュレーションの公式規定では、**サーバーを介さない外部通信・プロセス間通信（IPC）の禁止**や、**運営マシン（CPU 中心）でのローカル完結実行**が求められます。そのため、試合中に外部 LLM API や別プロセスの監督 AI と通信する構成は規定違反や計算資源不足になりやすい一方、学習済みの軽量モデルを **ONNX として各エージェントプロセス内に組み込んで推論する構成** であれば、20ms 周期を圧迫せず規定にも適合させやすくなります。

---

## 3. 現状の到達点と、なぜ今は試合の既定にしていないか

### C# コードに今もパラメータが残っている理由

`src/agents/Rcss3d.Agent/Skill/` には、現在も `WalkParameters.cs`・`KickParameters.cs`・`GetUpParameters.cs` が直接定義されています。理由は 3 つあります。

1. **ONNX 化されているのは現在「歩行」だけ**であり、キックと起き上がりは引き続きキーフレーム制御（＋ CMA-ES の外部 JSON 上書き）を使っているため。
2. **残差モード（`base_mode = ik_walk`）の ONNX 歩行**でも、土台として C# 側の `WalkSkill` と `WalkParameters` を動かし続けているため。
3. **ベースライン比較やテストのため**、オプション未指定時は従来の基準パラメータで動く設計にしているため。

### 学習成果の適用方法（`--walk-onnx` / `--walk-params` 等）

`make team` や `make match-11v11` をオプションなしで実行した場合は、既定の C# 基準実装が使われます。学習済みプリセットを使う場合は起動オプションで明示的に指定します（詳細は [`docs/setup.md`](./setup.md) および各詳細ドキュメントを参照）。

```bash
# CMA-ES プリセット（type 0 向け）＋ ONNX 歩行を組み合わせて起動する例
make agent AGENT_ARGS="--soccer --walk-onnx presets/rl/walk_policy.onnx --walk-params presets/cmaes/walk_type0.json --kick-params presets/cmaes/kick_type0.json --getup-params presets/cmaes/getup_type0.json"
```

### 現在の到達点と次の課題

| 項目 | 現在の状態 | 残っている課題（これからやること） |
| --- | --- | --- |
| **歩行（PPO + 残差 ONNX）** | `presets/rl/walk_policy.onnx`（type 0）は直進で 15 秒 **平均 6.02 m・無転倒（5/5）** を達成（CMA-ES IK 単体 4.14 m 比 +45%） | `--command-mode forward` 学習のため、**停止指令時の前進ドリフト（+0.89 m）** と **横ブレ（最大 1.15 m）** が残る。全方位（`omni`）の継続学習と 11vs11 の異種タイプ（Type 0〜3）検証を経て試合の標準へ昇格させる |
| **起き上がり（CMA-ES）** | `presets/cmaes/getup_type0.json` でうつ伏せ 12/12・仰向け 8/8 安定復帰を達成 | 異種タイプ（Type 1〜4）への横展開 |
| **歩行（CMA-ES IK）** | Issue #59 の再学習（v3）で `presets/cmaes/walk_type0.json` を更新（16 試行平均 `4.12 → 4.26`、横ずれ `0.18 → 0.10 m`、転倒 0/16） | 3vs3 では旧プリセットと明確な差が出ていない |
| **キック（CMA-ES）** | `kick_type0.json` は据え置き。v3 再学習でも既定値比で有意差がなく、静止キック（`--kick-test`）は全試行で転倒した | 転ばないキックの獲得にはキーフレーム構造自体の見直しが必要（当面は既定値を推奨） |
| **戦術（FatProxy）** | 3vs3 で 18 パラメータを最適化するパイプライン・クラッシュ復旧まで構築済み | 3vs3 での得点力向上（0-0 打開）、および将来的には戦況に応じた動的戦術切り替えの検討 |

---

## 4. 詳細ドキュメント一覧

各パイプラインの CLI オプション・報酬設計・観測契約・実験数値の記録は、以下のドキュメントを参照してください。

| ドキュメント | 内容 |
| --- | --- |
| [基本動作の CMA-ES 最適化](./learning/cmaes.md) | `presets/cmaes/`、Issue #49・#59 の評価改善（キック試験・両方向起き上がり・外れ値検出・時刻停止対策）と v3 再学習（歩行更新） |
| [PPO + ONNX 歩行パイプライン](./learning/ppo-onnx.md) | `src/tools/rl/`、45 次元観測 / 22 次元行動の契約、位相・鏡映・残差 RL、`presets/rl/walk_policy.onnx` 評価結果 |
| [FatProxy 戦術・フォーメーション最適化](./learning/tactics-fatproxy.md) | `src/tools/tactics/`、18 パラメータの定義、ビルトイン `FatProxyBridge` の仕様、自己対戦とクラッシュ復旧 |
| [自動ベンチマーク・試合評価ランナー](./learning/benchmark.md) | `src/tools/benchmark/`、`make benchmark` の使い方と 3vs3 / 11vs11 の A/B 比較 |
| [論文・技術レポート一覧](./papers.md) | CMA-ES / PPO+ONNX の実験結果をまとめた技術レポート（PDF / LaTeX） |
