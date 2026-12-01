# RCSS3D エージェント共通仕様書（言語非依存）

**RoboCup 3D Soccer Simulation（`rcssserver3d`）向けエージェントの外部仕様・機能一覧・状態遷移**をまとめたドキュメントです。  
本設計作成にあたり、[FCPCodebase](https://github.com/m-abr/FCPCodebase) (Python)、[utaustinvilla3d](https://github.com/LARG/utaustinvilla3d) (C++)、[magmaRelease](https://github.com/magmaOffenburg/magmaRelease) (Java)の 3 ベースコードに共通して見られる点を解析しました。

内部のモジュール分割やクラス設計については [docs/architecture.md](./architecture.md) を参照してください。

> 本書の定数は、`third_party/` 配下の 3 実装と、`magmaRelease/config/rcserver/data/`（Magma 同梱のサーバー設定: `naosoccersim.rb`・`rsg/agent/nao/*.rsg`）から確認した値です。大会ごとにサーバー設定が変わる可能性があるため、実運用時は使用する `rcssserver3d` の設定ファイルで再確認してください。

---

## 1. シミュレータ通信仕様（`rcssserver3d`）

### 1.1 トランスポートとフレーミング
- **プロトコル**: TCP（エージェント用デフォルトポート `3100`）
- **フレーム形式**: `[4 バイト符号なし整数 (Big-Endian: ペイロード長)] + [ASCII 文字列 (S 式)]`
  - 1 フレームに複数の S 式が連結されて届く／送る（例: `(time (now 12.34))(GS (t 0.00) (pm BeforeKickOff))(GYR ...)...`）。
  - 受信値に `nan` が含まれることがある。パーサは `nan` を数値として受理し、その観測（例: 視覚のライン）を破棄できるようにすること（FCP `World_Parser.py`、UT `parser.cc`）。
- **周期**: サーバーの 1 サイクルは `20ms`（`50Hz`）。毎サイクル 1 メッセージ受信し、**1 メッセージ返信**する。
- **同期モード（`agentSyncMode`）と `(syn)`**:
  - `(syn)` は**エージェント → サーバー**方向の指令で、「このサイクルの思考と送信が完了した」ことを通知する。3 実装とも**毎回の送信メッセージ末尾に必ず `(syn)` を付与**している（Magma `ServerMessageEncoder.java`、UT `main.cc`、FCP `Server_Comm.py`）。非同期モードのサーバーは `(syn)` を無視するため、常に付けておけばよい。
  - 同期モードではサーバーが全エージェントの `(syn)` を待ってから進むため、パケット落ちは起きない。非同期（リアルタイム）モードで応答が 20ms を超えると、送信した指令は後続サイクルに適用される（＝実質的な遅延・指令の取りこぼし）。FCP はこれを「packet lost」としてログ出力している。
- **関節速度指令は保持される**: ヒンジ関節のエフェクタに設定した角速度は、**次の指令が来るまでサーバー側で適用され続ける**。指令の送信を忘れたり遅延したりすると関節が目標を行き過ぎ（オーバーシュート）、転倒や異常姿勢の原因になる。FCP は毎サイクル全関節の速度を明示的に送り、送信後に内部の目標速度を 0 にリセットしている。

### 1.2 初期化ハンドシェイク
1. サーバーへ TCP 接続
2. ロボットモデル読み込み要求を送信:
   - 異種ロボット: `(scene rsg/agent/nao/nao_hetero.rsg <type>)`（`<type>` は `0`〜`4`。FCP `Server_Comm.py`、Magma `INaoConstants.java`）
   - 標準モデル: `(scene rsg/agent/nao/nao.rsg)`
3. サーバーから 1 フレーム受信（Magma は最初のメッセージ受信をトリガに次へ進む）
4. チーム登録を送信: `(init (unum <1..11>)(teamname <TeamName>))`
5. サーバーから受信し、以降は 20ms サイクルのメインループへ移行
   - FCP は同期モードで複数エージェントを起動する際、初期化時の `(syn)` の順序ずれ（サーバー側の不具合。主に 11 番で発生）を回避するため、初期化直後に追加の `(syn)` を送っている。
6. 自チームのサイド（左右）は `GS` の `team` 項目（`left`/`right`）で確定する（§1.6）。
7. キックオフ前（`BeforeKickOff`）および得点直後（`Goal_Left`/`Goal_Right`）に初期配置へワープ: `(beam <x> <y> <rot_deg>)`（§1.5）

### 1.3 センサー（Perceptor）と更新周期

| 記号 | 名称 | 更新周期 | 書式・単位 |
| --- | --- | --- | --- |
| `time` | サーバー時刻 | 毎サイクル | `(time (now <sec>))`。試合時間とは別物（§1.3.1） |
| `GS` | ゲーム状態 | 毎サイクル | `(GS (unum <n>) (team left\|right) (t <試合時間 sec>) (pm <PlayMode>) (sl <左得点>) (sr <右得点>))`。`unum`・`team` は初期化直後など一部のメッセージにしか含まれない |
| `HJ` | ヒンジ関節角 | 毎サイクル | `(HJ (n <名前>) (ax <角度 deg>))` × 関節数 |
| `GYR` | ジャイロ | 毎サイクル | `(GYR (n torso) (rt <x> <y> <z>))`。胴体の角速度（**deg/s**） |
| `ACC` | 加速度計 | 毎サイクル | `(ACC (n torso) (a <x> <y> <z>))`（**m/s²**）。直立静止時は重力反力により z ≈ +9.81 |
| `FRP` | 足裏圧力（Force Resistance） | **接地時のみ** | `(FRP (n lf\|rf) (c <px> <py> <pz>) (f <fx> <fy> <fz>))`。足ローカル座標の作用点と力ベクトル。Type 4 はつま先 `lf1`/`rf1` も届く |
| `TCH` | 接触センサー | 構成により | `(TCH (n <名前>) (val 0\|1))`（Magma が対応。NAO 標準構成では通常届かない） |
| `AgentState` | エージェント状態 | 構成により | `(AgentState (temp <温度>) (battery <残量>))`（Magma が対応） |
| `See` | 視覚 | **60ms（3 サイクルに 1 回）** | 下記 §1.3.2 |
| `hear` | 聴覚 | 発話があったとき | `(hear <team> <time> self\|<方向 deg> <msg>)`（§1.7） |

未知のタグは読み飛ばせるパーサにしておくこと（FCP・Magma はログ出力して継続）。

#### 1.3.1 時刻の 2 系統
- **サーバー時刻**（`time now`）: シミュレーション開始からの単調増加時刻。速度計算・通信の時分割・タイムアウト判定などは**必ずこちら**を使う（UT `audio.cc` は「currentServerTime, NOT the game time」と明記）。
- **試合時間**（`GS t`）: 前後半の経過時間。プレイモードによって止まる・リセットされるため、時間差計算に使うと破綻する。

#### 1.3.2 視覚（`See`）の仕様
- **周期**: `RestrictedVisionPerceptor (setInterval 3)` により 3 サイクル（60ms）に 1 回（`naoneckhead.rsg`）。
  - 注意: FCP は `World.VISUALSTEP = 0.04`（40ms）という定数を持ち、ボール速度推定などに使っている一方、同コードベース内のコメント（`scripts/gyms/Basic_Run.py`）は「3 ステップごとに更新」と記載しており、実装内で不整合がある。自作時はサーバー設定値（`setInterval`）と実測で決めること。
- **視野**: `setViewCones 120 120`（水平・垂直ともに ±60°）。ノイズあり（`addNoise true`）。
- **座標系**: すべて**カメラ（頭部）基準の極座標** `(pol <距離 m> <水平角 deg> <垂直角 deg>)`。フィールド座標へ変換するには、`hj1`/`hj2` と順運動学から求めた**カメラ → 胴体 → フィールドの同次変換行列**が必要（§1.6）。
- **観測対象**:

| タグ | 内容 |
| --- | --- |
| `B` | ボール `(B (pol d h v))` |
| `F1L` `F2L` `F1R` `F2R` | コーナーフラッグ |
| `G1L` `G2L` `G1R` `G2R` | ゴールポスト（上端） |
| `P` | 選手 `(P (team <名前>) (id <n>) (head (pol ...)) (rlowerarm (pol ...)) (llowerarm (pol ...)) (rfoot (pol ...)) (lfoot (pol ...)))`。見えている部位のみ含まれる |
| `L` | フィールドライン `(L (pol <始点>) (pol <終点>))`。視野で切り取られた線分 |
| `mypos` `myorien` `ballpos` | 自己位置・向き・ボール絶対位置。**公式設定では無効**（`setSenseMyPos false` 等）。学習・デバッグ用サーバー設定でのみ届く |

### 1.4 エフェクタ（Effector）と関節対応表

関節への指令は **目標角度ではなく角速度（単位: rad/s）** を送信する: `(<effector> <rad/s>)`。

- 受信する関節角（`HJ ax`）は **deg**、送信する角速度は **rad/s** と単位が異なる点に注意（FCP `Robot.py`: 内部で deg/step を計算し `× 0.87266463` で rad/s へ変換）。
- **最大角速度**: 351.77 deg/s ≒ **6.1395 rad/s**（1 サイクルあたり約 7.03°）。`naoarm.rsg` / `naoleg.rsg` / `naoneckhead.rsg` の `$MaxAbsJointSpeed`。足首関節（`lj5`/`lj6`）は異種タイプごとに別の上限を持つ（`naoleg.rsg` の `NaoType[type]['lj5_max_abs_speed']`）。
- 関節数: Type 0〜3 は **22 関節**、Type 4 は**つま先関節を加えた 24 関節**。

| 部位 | Perceptor (`HJ`) | Effector | 自由度・軸 | 可動域（deg） |
| --- | --- | --- | --- | --- |
| 頭部 | `hj1`, `hj2` | `he1`, `he2` | 首 Yaw, 首 Pitch | `hj1`: −120〜120 / `hj2`: −45〜45 |
| 左腕 | `laj1` 〜 `laj4` | `lae1` 〜 `lae4` | 肩 Pitch, 肩 Roll, 上腕 Yaw（肘 Yaw）, 肘 Roll | `laj1`: −120〜120 / `laj2`: −1〜95 / `laj3`: −120〜120 / `laj4`: −90〜1 |
| 右腕 | `raj1` 〜 `raj4` | `rae1` 〜 `rae4` | 同上 | `raj1`: −120〜120 / `raj2`: −95〜1 / `raj3`: −120〜120 / `raj4`: −1〜90 |
| 左脚 | `llj1` 〜 `llj6` | `lle1` 〜 `lle6` | 股関節 YawPitch（45° 傾斜軸）, 股 Roll, 股 Pitch, 膝 Pitch, 足首 Pitch, 足首 Roll | `llj1`: −90〜1 / `llj2`: −25〜45 / `llj3`: −25〜100 / `llj4`: −130〜1 / `llj5`: −45〜75 / `llj6`: −45〜25 |
| 右脚 | `rlj1` 〜 `rlj6` | `rle1` 〜 `rle6` | 同上 | `rlj1`: −90〜1 / `rlj2`: −45〜25 / `rlj3`: −25〜100 / `rlj4`: −130〜1 / `rlj5`: −45〜75 / `rlj6`: −25〜45 |
| つま先（Type 4 のみ） | `llj7`, `rlj7` | `lle7`, `rle7` | つま先 Pitch | −1〜70 |

可動域は FCP `world/commons/robots/nao{0..4}.xml` の値（全タイプ共通）。

#### 1.4.1 左右対称性の補正（重要）
左右の対応関節のうち、**`rlj2`, `rlj6`, `raj2`, `laj3`, `laj4` の 5 関節は回転軸の向きが反対側と逆**になっている（上表の可動域が左右で符号反転している関節があるのはこのためだが、`laj3`/`raj3` はどちらも −120〜120 のため表からは反転が読み取れない点に注意）。FCP はこれらの関節について「受信角度」「送信速度」「運動学計算」のすべてで符号を反転し、内部では左右対称な値として扱っている（`Robot.py` の `FIX_PERCEPTOR_SET` / `FIX_EFFECTOR_MASK`）。左右ミラーの動作（歩行・キック）を作る際は、この補正を **通信・パーサ層（`SExpParser` / `EffectorBuilder` の境界）に一元化** して内部表現を統一する。

#### 1.4.2 その他のエフェクタ
- `(beam <x> <y> <rot_deg>)`: 初期配置へのワープ（§1.5）
- `(say <msg>)`: 味方へのメッセージ送信（§1.7）
- `(syn)`: 思考完了の通知（§1.1）
- `(pass)`: パスモード要求（新しめのルールで追加。Magma・FCP が対応）
- `(proxy <cmd> ...)`: FatProxy 用の高レベル指令（§1.9）

### 1.5 `beam` の制約
- **使用可能なプレイモード**: `BeforeKickOff`, `Goal_Left`, `Goal_Right` のみ（UT `beamablePlayMode()`）。
- **座標系・範囲**: 自チーム基準（自陣ゴールが −x）。右チームでもサーバー側で反転されるため、左右で同じ座標を送ってよい。なお、`beam` は**自陣内（`x <= 0`）でのみ有効**。
- **ノイズ**: 要求位置に `BeamNoiseXY = 0.05` m、`BeamNoiseAngle = 10.0` deg のノイズが加わる（`naosoccersim.rb`）。
- `beam` を送るサイクルでも**関節指令（立ち姿勢の維持など）は毎回送る**。
- `beam` 可能なモード中に転倒している場合は、起き上がり動作を行わずに `beam` で姿勢ごとリセットするのが王道（UT `naobehavior.cc:319`）。
- 公式試合では使えない「非公式 beam」（モニターポート経由で 3D 位置を指定）が FCP・UT に存在する（§1.10）。

### 1.6 座標系・フィールド寸法・ランドマーク

#### 座標系
- **右手系・Z 軸上向き**。フィールド中心が原点、単位は m、角度は deg（反時計回りが正）。
- **自チーム視点では自陣ゴールが常に −x 側、相手ゴールが +x 側**となるように座標を扱う。
  - 右サイドのチームでは、視覚で観測したランドマークの名前（`F1L` 等）はサーバー絶対座標の名前のままなので、**ランドマークの既知座標を 180° 回転（x, y の符号反転）させて**照合する必要がある（FCP `World_Parser.py` の `LEFT_SIDE_FLAGS` / `RIGHT_SIDE_FLAGS`）。
  - `GS` の得点 `sl`/`sr` も、自チームが右なら入れ替えて解釈する。
- 前後半でのサイド交代はない（`ChangeSidesInSecondHalf = false`）。

#### フィールド寸法（`naosoccersim.rb`・UT `headers/Field.h`）

| 項目 | 値 |
| --- | --- |
| フィールド長 × 幅 | 30.0 m × 20.0 m |
| ゴール 幅 × 奥行 × 高さ | 2.1 m × 0.6 m × 0.8 m |
| ペナルティエリア 長 × 幅 | 1.8 m × 3.9 m |
| ボール 半径 / 質量 | 0.042 m / 0.026 kg |
| フリーキック時の相手との距離 | 2.0 m |

#### ランドマーク座標（左チーム視点 = サーバー絶対座標）

| 名前 | 座標 (x, y, z) | 名前 | 座標 (x, y, z) |
| --- | --- | --- | --- |
| `F1L` | (−15, +10, 0) | `G1L` | (−15, +1.05, 0.8) |
| `F2L` | (−15, −10, 0) | `G2L` | (−15, −1.05, 0.8) |
| `F1R` | (+15, +10, 0) | `G1R` | (+15, +1.05, 0.8) |
| `F2R` | (+15, −10, 0) | `G2R` | (+15, −1.05, 0.8) |

右チームの場合はすべて (x, y) → (−x, −y) に変換して使う。

### 1.7 チーム通信（`say` / `hear`）
- **文字数**: 最大 20 文字。
- **使用可能文字**: 0x20〜0x7E の印字可能 ASCII のうち、空白・`(`・`)` を除くもの。さらに既知の不具合として、`'` や `"` を含むとメッセージが切れる、`\` が末尾や連続で現れると壊れる、先頭の `;` が問題を起こす（FCP `Radio.py`）。安全な文字集合に絞ってエンコードすること。
- **受信書式**: `(hear <team> <time> self <msg>)`（自分の発話）または `(hear <team> <time> <方向 deg> <msg>)`（他者の発話）。相手チームの発話も届くため、`team` で自チームのみに絞る。
- **帯域制約と時分割**: サーバーが 1 エージェントに届ける発話は限られるため、3 実装ともサーバー時刻に基づく時分割で発話者を決めている。
  - UT: `cycles = int(serverTime × 50 + 0.1)` とし、`cycles % (11 × 2) == (unum − 1) × 2` のサイクルだけ発話（2 サイクルごとに 1 人）。
  - FCP: `int(serverTime × 25 + 0.1)` を基準に、9 フェーズ（`% 9`）とグループ番号（`% 3`）の組み合わせで発話順を巡回（`Radio.py:123,176`）。
- 受信には 1 サイクル（20ms）の遅延がある（FCP `Radio.py` のコメント）。

### 1.8 異種ロボット（Hetero NAO Type 0〜4）

| Type | 主な違い（標準 Type 0 との差、FCP `nao{n}.xml` より） |
| --- | --- |
| 0 | 標準 NAO（22 関節） |
| 1 | 太もも・すねが長い（脚長増）、腕の付け根位置が外側 |
| 2 | 体格は Type 0 と同じ。足首関節の最大速度などサーバー側パラメータが異なる |
| 3 | 股関節の左右間隔が広い（0.055 → 約 0.073 m）、脚・腕がさらに長い |
| 4 | **つま先関節 `llj7`/`rlj7` を持つ 24 関節**。足パーツが分割され `FRP` に `lf1`/`rf1` が追加 |

- 正確なパラメータ表（`NaoType[type][...]`）はサーバー本体（`rcssserver3d` の `naorobottypes.rb` 相当）にあり、`third_party/` には含まれない。
- 1 チーム内のタイプ構成には制約がある（`MaxRobotTypeCount = 7`, `MinRobotTypesCount = 3`, `MaxSumTwoRobotTypes = 9`）。
- 実装上は、**運動学パラメータ・関節数・初期の beam 高さ・歩行パラメータをタイプごとに切り替える**仕組みが必要（FCP: `nao{0..4}.xml` と `BEAM_HEIGHTS`、Magma: `magma/robots/nao1`〜`nao3`, `naotoe`）。

### 1.9 FatProxy
- 関節制御の代わりに `(proxy dash <前進> <横> <回転>)`・`(proxy kick <強さ> <方向> <仰角>)` などの高レベル指令で選手を動かせる中継サーバー。戦術研究や学習の高速化に使う。
- 3 実装とも対応している（FCP `Agent.py` の `fat_proxy_*`、UT `start_fat_proxy.sh` と `servercomm/primitives.cc`、Magma `ProxyEffector` と `*Thin` 系クラス）。
- 自作時は「スキル層の出力を関節速度にするか proxy 指令にするか」を差し替えられる構成にしておくと、意思決定層だけを先に開発できる。

### 1.10 補助的なポート
- **モニターポート `3200`**: トレーニング用コマンド（非公式 beam、ボール配置など）を送れる。公式試合では使用不可。FCP（`config.json`）と UT（`main.cc`）が学習・テスト用に接続する。
- **RoboViz 描画**: UDP（デフォルトポート `32769`）。3D フィールド上への点・線・円・ポリゴン・テキストのリアルタイム描画（自己位置推定・経路・ロールの可視化）。

### 1.11 主な試合ルール・反則制約（`naosoccersim.rb`）
実装時に無視すると反則判定やフィールド外への強制移動（reposition）が発生する主要ルール。

- **キックオフ**: 相手陣への進入禁止、およびキッカーの二度蹴り禁止。自動キックオフ有効時の待機時間は `WaitBeforeKickOff = 30` 秒。
- **フリーキック・セットプレー**: 守備側はボールから `FreeKickDistance`（2.0 m）以上離れる必要があり、近づくと `FreeKickMoveDist`（2.2 m）の位置へ強制移動される。
- **密集（Crowding）**: `MaxTouchGroupSize = 2`（同一チーム選手が密集して接触し続けると反則・強制移動）。
- **チャージング（Charging）**: `UseCharging` が有効な場合、相手選手への過度な突進はチャージング反則となる（`Charging*` 系パラメータで判定）。
- **停止・ドロップボール時間**: スローイン・キックイン等の停止時間（`RuleKickInPauseTime`）や、ボールが動かない場合のドロップボール時間（`RuleDropBallTime = 15` 秒）。

---

## 2. 機能一覧

| ID | カテゴリ | 機能名 | 概要 | 優先度 |
| --- | --- | --- | --- | --- |
| F-01 | 通信・パーサ | TCP 送受信・フレーミング | 4 バイト長プレフィックス付き S 式の送受信、ハンドシェイク、毎回の `(syn)` 付与、送信時の左右対称性補正 | MVP |
| F-02 | 通信・パーサ | S 式パーサ | 受信文字列を構造化データ（`Perception`）へ高速変換。受信時の左右対称性補正、`nan`・未知タグ耐性を含む | MVP |
| F-03 | モータ制御 | 関節 PID（P/PD）制御 | 目標角度（deg）と現在角度の差分から角速度指令（rad/s）を計算し、最大速度・可動域でクランプ | MVP |
| F-04 | 身体モデル | 転倒・姿勢判定 | 加速度計・ジャイロから直立／仰向け／俯せ／横倒れを判定 | MVP |
| F-05 | 身体モデル | 順運動学（FK）・逆運動学（IK） | 関節角（22／24）から頭・カメラ・足裏・重心座標を算出、足先目標から関節角を逆算。異種タイプごとのパラメータ切替 | 標準 |
| F-06 | 世界モデル | 視覚オブジェクト管理・補間 | 60ms ごとの `See` を カメラ行列でフィールド座標へ変換して保持し、未観測ステップ（20ms×2）を補間・減衰 | 標準 |
| F-07 | 世界モデル | 自己位置推定（Localization） | フラッグ・ゴール・ラインの観測とオドメトリから自身の `(x, y, z, yaw)` を推定（パーティクルフィルタ等）。左右サイドに応じたランドマーク座標の切替 | 標準 |
| F-08 | 世界モデル | ボール軌道予測 | ボールの過去観測から速度・到達予測位置を算出（カルマンフィルタ・物理モデル等） | 発展 |
| F-09 | スキル・動作 | キーフレーム動作再生 | 時間＋目標関節角テーブルの線形補間で起き上がり・キックを実行 | MVP |
| F-10 | スキル・動作 | 首振り（能動視覚） | ボールやランドマークを視野（±60°）に収めるための `hj1/hj2` 制御 | 標準 |
| F-11 | スキル・動作 | 全方位歩行エンジン | 目標速度 `(vx, vy, vtheta)` に従い二足歩行（IK ベースまたは RL/ONNX 推論） | 標準 |
| F-12 | 意思決定 | 基本行動選択（FSM） | 転倒復帰・キックオフ配置・ボール追跡・キック等の高レベル切替。スキルの割り込み可否（起き上がりは中断不可等）を管理 | MVP |
| F-13 | 意思決定 | チーム戦術・ロール割り当て | フォーメーション計算、誰がボールを追うかの役割分担（ハンガリー法等） | 発展 |
| F-14 | チーム通信 | 発話エンコード／デコード | 20 文字・使用可能文字の制約内で自位置・ボール位置・転倒状態を圧縮し、時分割で共有 | 発展 |
| F-15 | デバッグ | RoboViz 描画クライアント | UDP `32769` 経由で推定位置・目標地点・デバッグ文字列を表示 | 標準 |
| F-16 | 意思決定 | 経路計画・障害物回避 | 他選手を避けて目標地点へ向かう経路を計算（A*・回避ベクトル・円弧経路等） | 標準 |
| F-17 | 身体モデル | 異種ロボット管理 | Type 0〜4 ごとの関節数・リンク長・歩行パラメータ・beam 高さの切替 | 標準 |
| F-18 | 通信・パーサ | FatProxy 対応 | 関節指令の代わりに `(proxy ...)` 指令を出力するモード | 発展 |

---

## 3. ステートマシン図

### 3.1 エージェント行動ステートマシン

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Initializing : TCP 接続
    Initializing --> Active : scene と init 完了
    Active --> Disconnected : 接続切断 または 終了

    state Active {
        [*] --> WaitingKickOff
        WaitingKickOff --> Standing : PlayOn または 自チームのキックオフ
        Standing --> Walking : 目標地点へ移動が必要
        Walking --> Standing : 目標到達
        Walking --> Kicking : ボールがキック可能範囲内
        Standing --> Kicking : ボールがキック可能範囲内
        Kicking --> Standing : キック完了 または 中断

        Standing --> Fallen : 転倒検知
        Walking --> Fallen : 転倒検知
        Kicking --> Fallen : 転倒検知
        WaitingKickOff --> Fallen : 転倒検知
        Fallen --> GettingUp : 仰向け・俯せ・横倒れを判定
        GettingUp --> Standing : 起き上がり完了
        GettingUp --> Fallen : 起き上がり失敗

        Standing --> WaitingKickOff : BeforeKickOff または Goal 発生
        Walking --> WaitingKickOff : BeforeKickOff または Goal 発生
        Kicking --> WaitingKickOff : BeforeKickOff または Goal 発生
    }
```

- `WaitingKickOff` 中も `beam` と同時に関節指令（立ち姿勢の維持）を送り続ける。
- 起き上がり中（`GettingUp`）は他スキルに割り込まれないようにする（FCP `Agent.py` は Get_Up 完了まで状態を固定）。
- 転倒判定は全プレイモード共通で、意思決定より先に評価する。

### 3.2 試合プレイモード（PlayMode）の基本遷移

`GS` の `pm` で届くプレイモード名には**サイド付き**のものが多い。自チームが左か右かで「自チームの」「相手の」に読み替えること（FCP `World_Parser.py` の `LEFT_PLAY_MODE_TO_ID` 等）。

| 種別 | プレイモード名 |
| --- | --- |
| 試合進行 | `BeforeKickOff`, `PlayOn`, `GameOver` |
| キックオフ | `KickOff_Left`, `KickOff_Right` |
| 得点 | `Goal_Left`, `Goal_Right` |
| セットプレー | `KickIn_Left/Right`, `corner_kick_left/right`, `goal_kick_left/right`, `free_kick_left/right`, `direct_free_kick_left/right`, `offside_left/right`, `pass_left/right` |

```mermaid
stateDiagram-v2
    [*] --> BeforeKickOff
    BeforeKickOff --> KickOff : 審判のキックオフ指示
    KickOff --> PlayOn : キッカーがボールに触れる または 制限時間経過
    PlayOn --> SetPlay : ボールアウト または ファウル
    SetPlay --> PlayOn : セットプレー実行 または 制限時間経過
    PlayOn --> Goal : 得点
    Goal --> KickOff : 得点後の停止時間経過で失点側のキックオフ
    PlayOn --> BeforeKickOff : 前半終了
    PlayOn --> GameOver : 後半終了
    GameOver --> [*]
```

- `KickOff` は `KickOff_Left`/`KickOff_Right`、`Goal` は `Goal_Left`/`Goal_Right`、`SetPlay` は上表のセットプレー各種を表す。
- 得点後の停止時間は `RuleGoalPauseTime = 3.0` 秒、前後半はそれぞれ `RuleHalfTime = 300` 秒（`naosoccersim.rb`）。
- `AutomaticKickOff = false` の設定では、`BeforeKickOff` からの遷移は審判（モニター）の操作待ちとなる。
- Goal 後の遷移先は上図のとおりと想定しているが、サーバー版により `BeforeKickOff` を経由する可能性があるため、エージェントは「`Goal_*` 中に beam、次に来たキックオフ系モードで再開」という作りにしておくと安全。

---

## 4. ゼロから組むときのハマりポイント

| # | ハマりポイント | 対策 |
| --- | --- | --- |
| 1 | 関節角は deg、関節速度指令は rad/s | 単位変換を `JointController` に一元化する |
| 2 | 関節速度はサーバーで保持され続ける | 毎サイクル全関節の速度を送る（止めたい関節は 0 を明示） |
| 3 | 5 関節の軸が左右で逆向き | 対称性補正を通信・パーサ層境界（`SExpParser` / `EffectorBuilder`）に一元化（§1.4.1） |
| 4 | `See` はカメラ基準の極座標 | 首の角度と FK でカメラ行列を作り、フィールド座標へ変換 |
| 5 | 右チームではランドマーク座標が反転 | サイド確定後にランドマーク表を切り替える（§1.6） |
| 6 | 試合時間で時間差を計算してしまう | 時間計算はサーバー時刻（`time now`）を使う |
| 7 | `(syn)` を送らない | 同期モードのサーバーが止まる。毎回の送信末尾に付与 |
| 8 | 異種タイプの scene 指定にタイプ番号を付け忘れる | `(scene rsg/agent/nao/nao_hetero.rsg <type>)` |
| 9 | Type 4 で関節数を 22 固定にしている | 関節数・FRP 名をタイプ依存にする |
| 10 | 受信値の `nan`、未知タグでパーサが落ちる | `nan` を受理して観測を破棄、未知タグは読み飛ばす |
| 11 | `say` に使えない文字を入れて途中で切れる | 安全な文字集合でエンコード（§1.7） |
| 12 | `beam` が使えないプレイモードで送る | `BeforeKickOff`・`Goal_*` のみで送る |
| 13 | センサー軸の取り違え | 実装ごとに軸の並びが異なる（UT は `parser/parser.cc:338-339` でジャイロの x/y を入れ替えている）。実機ログで符号を確認する |

---

## 5. ゼロから組むときの段階的ロードマップ

1. **Milestone 1（疎通・関節制御）**: F-01〜F-03（TCP 接続・S 式パーサ・P 制御で直立＆手振り）
2. **Milestone 2（可視化・定型動作）**: F-04, F-09, F-15（転倒判定・キーフレームで起き上がり・RoboViz 描画）
3. **Milestone 3（見る・歩く）**: F-05〜F-07, F-10, F-11, F-17（首振り・自己位置推定・歩行エンジンまたは ONNX 推論・異種タイプ対応）
4. **Milestone 4（1 対 1 でサッカー）**: F-12, F-16（ボール追跡 → 位置合わせ → キックの基本ループ、障害物回避）
5. **Milestone 5（11 対 11 チーム戦術）**: F-08, F-13, F-14, F-18（フォーメーション・役割分担・チーム内通信・ボール予測・FatProxy での戦術検証）
