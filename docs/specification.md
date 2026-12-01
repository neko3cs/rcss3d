# RCSS3D エージェント共通仕様書（言語非依存）

Python（`FCPCodebase`）・C++（`utaustinvilla3d`）・Java（`magmaRelease`）の 3 ベースコードに共通する、**RoboCup 3D Soccer Simulation（`rcssserver3d`）向けエージェントの外部仕様・機能一覧・状態遷移**をまとめたドキュメントです。  
C#（.NET）をはじめ、任意の言語でゼロからエージェントを実装する際の基準仕様として利用します。

内部のモジュール分割やクラス設計については [docs/architecture.md](./architecture.md) を参照してください。

---

## 1. シミュレータ通信仕様（`rcssserver3d`）

### 1.1 トランスポートとフレーミング
- **プロトコル**: TCP（デフォルトポート `3100`）
- **フレーム形式**: `[4 バイト符号なし整数 (Big-Endian: ペイロード長)] + [ASCII 文字列 (S 式)]`
- **同期ルール**: 1 サイクル（`20ms` / `50Hz`）ごとにサーバーから 1 メッセージ受信し、**必ず 1 メッセージ返信**する。20ms を超過して応答が遅れるとステップ落ちが発生し、関節角速度指令が暴走して自己衝突（`self collision`）の原因になる。

### 1.2 初期化ハンドシェイク
1. サーバーへ TCP 接続
2. ロボットモデル読み込み要求を送信: `(scene rsg/agent/nao/nao.rsg)`（異種タイプは `nao_hetero.rsg`）
3. サーバーから 1 フレーム受信
4. チーム登録を送信: `(init (unum <1..11>)(teamname <TeamName>))`
5. サーバーから 1 フレーム受信（以降は 20ms サイクルのメインループへ移行）
6. キックオフ前（`BeforeKickOff` 等）に初期配置へワープ: `(beam <x> <y> <rot_deg>)`

### 1.3 センサー（Perceptor）と更新周期

| 記号 | 名称 | 更新周期 | 内容 |
| --- | --- | --- | --- |
| `time` | シミュレーション時刻 | 20ms (毎周期) | `(time (now <sec>))` |
| `GS` | ゲーム状態 | 20ms (毎周期) | 試合時間・プレイモード（`PlayOn`, `BeforeKickOff` 等）・スコア・自チームサイド |
| `HJ` | ヒンジ関節角 | 20ms (毎周期) | 各関節の現在角度（deg）`(HJ (n hj1) (ax 0.0))` |
| `GYR` | ジャイロ | 20ms (毎周期) | 胴体の角速度 `(rt x y z)` |
| `ACC` | 加速度計 | 20ms (毎周期) | 胴体の加速度 `(a x y z)`（重力方向から転倒判定に利用） |
| `FRP` | 足裏圧力センサー | 20ms (接地時) | 左右足裏の接地中心点と反力ベクトル（`lf`, `rf`） |
| `See` | 視覚 | **60ms (3 周期に 1 回)** | 視野内のボール・ゴール・フラッグ・ライン・選手の極座標 `(pol dist theta phi)`（ノイズあり） |
| `hear` | 聴覚 | 随時 | チームメイトからの発話メッセージ（最大 20 文字 ASCII、距離・帯域制限あり） |

### 1.4 エフェクタ（Effector）と 22 関節対応表

関節への指令は **目標角度ではなく角速度（deg/s 相当）** を送信する。

| 部位 | Perceptor (`HJ`) | Effector | 自由度 |
| --- | --- | --- | --- |
| 頭部 | `hj1`, `hj2` | `he1`, `he2` | 2（Yaw, Pitch） |
| 左腕 | `laj1` 〜 `laj4` | `lae1` 〜 `lae4` | 4（肩 Pitch/Roll, 肘 Yaw/Roll） |
| 右腕 | `raj1` 〜 `raj4` | `rae1` 〜 `rae4` | 4（肩 Pitch/Roll, 肘 Yaw/Roll） |
| 左脚 | `llj1` 〜 `llj6` | `lle1` 〜 `lle6` | 6（股関節 YawPitch/Roll/Pitch, 膝, 足首 Pitch/Roll） |
| 右脚 | `rlj1` 〜 `rlj6` | `rle1` 〜 `rle6` | 6（股関節 YawPitch/Roll/Pitch, 膝, 足首 Pitch/Roll） |

その他の主なエフェクタ:
- `(beam <x> <y> <rot>)`: 初期配置への移動（許可されたプレイモード中のみ有効）
- `(say <msg>)`: 味方へのメッセージ送信（20 文字以内の印字可能 ASCII）
- `(syn)`: サーバーが同期モード（`agentSyncMode`）時に 1 ステップ完了を通知

### 1.5 デバッグ描画プロトコル（RoboViz）
- **プロトコル**: UDP（デフォルトポート `32769`）
- **用途**: 3D フィールド上への点・線・円・ポリゴン・テキストのリアルタイム描画（自己位置推定・経路・ロールの可視化）

---

## 2. 機能一覧

| ID | カテゴリ | 機能名 | 概要 | 優先度 |
| --- | --- | --- | --- | --- |
| F-01 | 通信・パーサ | TCP 送受信・フレーミング | 4 バイト長プレフィックス付き S 式の送受信とハンドシェイク | MVP |
| F-02 | 通信・パーサ | S 式パーサ | 受信文字列を構造化データ（`Perception`）へ高速変換 | MVP |
| F-03 | モータ制御 | 関節 PID（P/PD）制御 | 目標角度と現在角度の差分から角速度指令を計算しクランプ | MVP |
| F-04 | 身体モデル | 転倒・姿勢判定 | 加速度計・ジャイロから直立／仰向け／俯せ／横倒れを判定 | MVP |
| F-05 | 身体モデル | 順運動学（FK）・逆運動学（IK） | 22 関節角から頭・足裏・重心座標を算出、足先目標から関節角を逆算 | 標準 |
| F-06 | 世界モデル | 視覚オブジェクト管理・補間 | 60ms ごとの `See` を保持し、未観測ステップ（20ms×2）を補間・減衰 | 標準 |
| F-07 | 世界モデル | 自己位置推定（Localization） | フラッグ・ゴール・ラインの観測とオドメトリから自身の `(x, y, z, yaw)` を推定 | 標準 |
| F-08 | 世界モデル | ボール軌道予測 | ボールの過去観測から速度・到達予測位置を算出（カルマンフィルタ等） | 発展 |
| F-09 | スキル・動作 | キーフレーム動作再生 | 時間＋目標関節角テーブルの線形補間で起き上がり・キックを実行 | MVP |
| F-10 | スキル・動作 | 首振り（能動視覚） | ボールやランドマークを視野に収めるための `hj1/hj2` 制御 | 標準 |
| F-11 | スキル・動作 | 全方位歩行エンジン | 目標速度 `(vx, vy, vtheta)` に従い二足歩行（IK ベースまたは RL/ONNX 推論） | 標準 |
| F-12 | 意思決定 | 基本行動選択（FSM） | 転倒復帰・キックオフ配置・ボール追跡・キック等の高レベル切替 | MVP |
| F-13 | 意思決定 | チーム戦術・ロール割り当て | フォーメーション計算、誰がボールを追うかの役割分担（ハンガリー法等） | 発展 |
| F-14 | チーム通信 | 発話エンコード／デコード | 20 文字制限内で自位置・ボール位置を圧縮して味方と共有 | 発展 |
| F-15 | デバッグ | RoboViz 描画クライアント | UDP `32769` 経由で推定位置・目標地点・デバッグ文字列を表示 | 標準 |

---

## 3. ステートマシン図

### 3.1 エージェント行動ステートマシン

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Initializing : "TCP 接続"
    Initializing --> WaitingKickOff : "scene / init 完了"

    state Active {
        [*] --> WaitingKickOff
        WaitingKickOff --> Standing : "beam 完了 & 試合開始 (PlayOn)"
        Standing --> Walking : "目標地点へ移動が必要"
        Walking --> Standing : "目標到達"
        Walking --> Kicking : "ボールがキック可能範囲内"
        Standing --> Kicking : "ボールがキック可能範囲内"
        Kicking --> Standing : "キック完了 / 中断"

        Standing --> Fallen : "転倒検知 (ACC/GYR)"
        Walking --> Fallen : "転倒検知 (ACC/GYR)"
        Kicking --> Fallen : "転倒検知 (ACC/GYR)"
        Fallen --> GettingUp : "仰向け/俯せ判定"
        GettingUp --> Standing : "起き上がり完了"
        GettingUp --> Fallen : "起き上がり失敗"
    }

    Active --> WaitingKickOff : "BeforeKickOff / Goal 発生"
    Active --> Disconnected : "接続切断 / 終了"
```

### 3.2 試合プレイモード（PlayMode）の基本遷移

```mermaid
stateDiagram-v2
    [*] --> BeforeKickOff
    BeforeKickOff --> KickOff : "キックオフ合図 (K / J)"
    KickOff --> PlayOn : "ボールを蹴る / 制限時間経過"
    PlayOn --> SetPlay : "ファウル / アウトオブバウンズ"
    SetPlay --> PlayOn : "セットプレー実行"
    PlayOn --> Goal : "得点"
    Goal --> BeforeKickOff : "リスタート"
    PlayOn --> GameOver : "前後半終了"
    GameOver --> [*]
```

---

## 4. ゼロから組むときの段階的ロードマップ

1. **Milestone 1（疎通・関節制御）**: F-01〜F-03（TCP 接続・S 式パーサ・P 制御で直立＆手振り）
2. **Milestone 2（可視化・定型動作）**: F-04, F-09, F-15（転倒判定・キーフレームで起き上がり・RoboViz 描画）
3. **Milestone 3（見る・歩く）**: F-05〜F-07, F-10, F-11（首振り・自己位置推定・歩行エンジンまたは ONNX 推論）
4. **Milestone 4（1 対 1 でサッカー）**: F-12（ボール追跡 → 位置合わせ → キックの基本ループ）
5. **Milestone 5（11 対 11 チーム戦術）**: F-08, F-13, F-14（フォーメーション・役割分担・チーム内通信・ボール予測）
