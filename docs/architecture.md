# RCSS3D エージェント王道アーキテクチャ設計（言語非依存）

各チームで採用される王道の **Sense → Think → Act 型の 6 層アーキテクチャ**を言語非依存で整理した設計ドキュメントです。  
本設計作成にあたり、[FCPCodebase](https://github.com/m-abr/FCPCodebase) (Python)、[utaustinvilla3d](https://github.com/LARG/utaustinvilla3d) (C++)、[magmaRelease](https://github.com/magmaOffenburg/magmaRelease) (Java)の 3 ベースコードに共通して見られる点を解析しました。

外部プロトコルや機能一覧・状態遷移は [docs/specification.md](./specification.md) を参照してください。

---

## 1. 既存 3 ベースコードとの対応表

パスは各リポジトリのルートからの相対パス。Magma は 2 層構成で、汎用基盤 `base/agent/src/main/java/hso/autonomy/agent/`（以下 **`hso:`**）と NAO／サッカー固有の `magmaagent/src/main/java/magma/agent/`（以下 **`magma:`**）に分かれている。

| 設計レイヤー | 責務 | Python (`FCPCodebase`) | C++ (`utaustinvilla3d`) | Java (`magmaRelease`) |
| --- | --- | --- | --- | --- |
| **① 通信・パーサ** | TCP 送受信・S 式パース・エフェクタ組み立て | `communication/Server_Comm.py`, `communication/World_Parser.py` | `main.cc`（TCP ループ）, `parser/`, `servercomm/primitives.cc`（エフェクタ文字列組み立て・FatProxy 指令） | `hso:communication/`, `magma:communication/`（`SimsparkChannel`, `ServerMessageParser`, `ServerMessageEncoder`） |
| **② 身体モデル** | 関節（22／24）・FK/IK・転倒判定・対称性補正 | `world/Robot.py`, `world/commons/robots/nao{0..4}.xml`, `math_ops/Inverse_Kinematics.py` | `bodymodel/`, `ikfast/`, `behaviors/checkfall.cc` | `hso:model/agentmodel/`, `magma:model/agentmodel/` |
| **③ 世界モデル** | 自己位置推定・ボール予測・他選手 | `world/World.py`, `world/commons/Other_Robot.py`, `cpp/localization/`, `cpp/ball_predictor/` | `worldmodel/`, `particlefilter/`, `kalman/` | `hso:model/worldmodel/`（`localizer/`）, `magma:model/worldmodel/` |
| **③' 思考モデル** | 意思決定用の集約情報（ボール保持者推定・キック位置評価等） | （`agent/Agent.py` 内で算出） | （`behaviors/strategy.cc` 内で算出） | `magma:model/thoughtmodel/` |
| **④ 意思決定** | 戦術・ロール・行動選択・経路計画 | `agent/Agent.py`, `world/commons/Path_Manager.py`, `cpp/a_star/` | `behaviors/naobehavior.cc`（`selectSkill`・`collisionAvoidance`）, `behaviors/strategy.cc` | `magma:decision/decisionmaker/`, `magma:decision/behavior/complex/path/` |
| **⑤ スキル・動作** | 歩行・起き上がり・キック・首振り | `behaviors/`（`Behavior.py`, `Head.py`, `Slot_Engine.py`, `custom/`） | `skills/`, `utwalk/`, `behaviors/kicking.cc` | `hso:decision/behavior/`, `magma:decision/behavior/`（`ikMovement/` 等） |
| **⑥ モータ制御** | 目標角度 → 角速度変換 | `world/Robot.py`（`set_joints_target_position_direct`）+ `Server_Comm.py` | `bodymodel/`（`computeTorque` の PID）+ `servercomm/primitives.cc` | `hso:communication/action/impl/HingeEffector.java` + `hso:model/agentmodel/` |
| **異種モデル** | Type 0〜4 のパラメータ切替 | `world/commons/robots/nao{0..4}.xml`, `Robot.BEAM_HEIGHTS` | `paramfiles/`（タイプ別パラメータ） | `magmaagent/.../magma/robots/nao`, `nao1`〜`nao3`, `naotoe` |
| **横断機能** | 描画・チーム通信・数学 | `world/commons/Draw.py`, `communication/Radio.py`, `math_ops/` | `rvdraw/`, `audio/`, `math/` | `common/src/main/java/magma/util/roboviz/`, `base/util/`（`hso.autonomy.util.geometry` 等） |

---

## 2. パッケージ図（レイヤー構成と依存関係）

上位層（意思決定・スキル）は下位層（モデル・数学）を参照するが、**モデル層や通信層は上位の戦術ロジックに一切依存しない**一方向依存を保つ。

```mermaid
flowchart TD
    subgraph Runtime["runtime（実行ループ）"]
        AR["AgentRuntime"]
    end

    subgraph Comm["communication（通信・パーサ）"]
        SC["ServerClient"]
        SP["SExpParser（対称性補正）"]
        EB["EffectorBuilder（syn 付与・対称性補正）"]
    end

    subgraph Model["model（状態表現・推定）"]
        RT["RobotType（Type 0〜4 定義）"]
        BM["BodyModel（FK / IK / 転倒判定）"]
        WM["WorldModel（自己位置・ボール・選手）"]
        LOC["Localizer / BallPredictor"]
        TM["ThoughtModel（意思決定用の集約情報）"]
    end

    subgraph Decision["decision（意思決定・戦術）"]
        DM["DecisionMaker / Strategy"]
        ROLE["RoleAssignment / Formation"]
        PATH["PathPlanner（障害物回避）"]
    end

    subgraph Skill["skill（行動・スキル実行）"]
        WALK["WalkSkill（歩行 / ONNX）"]
        KF["KeyframeSkill（起き上がり / キック）"]
        HEAD["HeadSkill（能動視覚）"]
    end

    subgraph Control["control（低レベル制御）"]
        PID["JointController（P / PD 制御・クランプ）"]
    end

    subgraph Cross["cross-cutting（横断機能）"]
        DRAW["RoboVizDrawer（UDP 32769）"]
        RADIO["TeamComm（say / hear）"]
        MATH["Math / Geometry"]
    end

    AR --> Comm
    AR --> Model
    AR --> Decision
    AR --> Skill
    AR --> Control
    AR --> Cross

    BM --> RT
    WM --> BM
    WM --> LOC
    TM --> WM
    Decision --> TM
    Decision --> WM
    Decision --> Skill
    Skill --> BM
    Skill --> WM
    Control --> BM
    RADIO --> WM

    Model --> MATH
    Skill --> MATH
    Decision --> MATH
```

---

## 3. クラス図（主要コンポーネント設計）

```mermaid
classDiagram
    class AgentRuntime {
        -ServerClient client
        -SExpParser parser
        -BodyModel body
        -WorldModel world
        -IDecisionMaker decisionMaker
        -SkillExecutor executor
        -JointController controller
        -IRoboVizDrawer drawer
        +Run(host, port, teamName, unum, robotType)
        -StepOnce()
    }

    class ServerClient {
        +Connect(host, port)
        +ReceiveFrame() string
        +SendFrame(sexp)
    }

    class SExpParser {
        +Parse(rawSExp) Perception
    }

    class Perception {
        +double ServerTime
        +GameStateInfo GameState
        +JointAngleMap JointAngles
        +Vector3 Gyro
        +Vector3 Accel
        +ForceResistanceList FootForces
        +VisionObjectList VisionObjects
        +HeardMessageList HeardMessages
        +bool HasVision
    }

    class RobotType {
        +int TypeId
        +int JointCount
        +JointLimitMap Limits
        +LinkParams Links
        +double BeamHeight
    }

    class BodyModel {
        +RobotType Type
        +JointAngleMap CurrentAngles
        +FallState FallState
        +Matrix4 CameraToField
        +Update(perception)
        +ComputeForwardKinematics()
        +SolveLegIK(targetPose)
    }

    class WorldModel {
        +bool IsLeftSide
        +Pose3D SelfPose
        +BallState Ball
        +PlayerStateList Teammates
        +PlayerStateList Opponents
        +GameStateInfo GameState
        +double LastVisionTime
        +Update(perception, body)
    }

    class ILocalizer {
        <<interface>>
        +EstimatePose(observations, body, prevPose) Pose3D
    }

    class IDecisionMaker {
        <<interface>>
        +SelectSkill(world, body) ISkill
    }

    class SkillExecutor {
        -ISkill current
        +Execute(next, world, body) JointTargets
    }

    class ISkill {
        <<interface>>
        +string Name
        +bool Interruptible
        +IsReady(world, body) bool
        +Execute(world, body) JointTargets
        +IsFinished() bool
        +Reset()
    }

    class WalkSkill {
        +Execute(world, body) JointTargets
    }

    class KeyframeSkill {
        -KeyframeSlotList slots
        +Execute(world, body) JointTargets
    }

    class JointController {
        +ComputeVelocities(currentAngles, targetAngles) EffectorVelocityMap
    }

    class IRoboVizDrawer {
        <<interface>>
        +DrawPoint(pos, color)
        +DrawLine(from, to, color)
        +SwapBuffers()
    }

    AgentRuntime --> ServerClient
    AgentRuntime --> SExpParser
    AgentRuntime --> BodyModel
    AgentRuntime --> WorldModel
    AgentRuntime --> IDecisionMaker
    AgentRuntime --> SkillExecutor
    AgentRuntime --> JointController
    AgentRuntime --> IRoboVizDrawer
    SExpParser ..> Perception : creates
    BodyModel --> RobotType
    WorldModel --> ILocalizer
    IDecisionMaker ..> ISkill : selects
    SkillExecutor --> ISkill
    ISkill <|.. WalkSkill
    ISkill <|.. KeyframeSkill
```

- `JointAngleMap` 等は「関節 ID → 値」の辞書型を表す（Mermaid のジェネリクス記法を避けるため別名にしている）。
- `SkillExecutor` は、実行中スキルが `Interruptible = false`（例: 起き上がり）なら完了まで切り替えを拒否し、切替時には新スキルの `Reset()` を呼ぶ。FCP の `Behavior.execute`（スキル名が変わると reset）や Magma の `IBehavior.switchFrom` と同じ役割。

---

## 4. アクティビティ図（1 サイクル 20ms の処理フロー）

```mermaid
flowchart TD
    Start(["20ms サイクル開始"]) --> Recv["サーバーから 1 フレーム受信"]
    Recv --> Parse["S 式を Perception へパース（対称性補正・nan/未知タグ破棄）"]
    Parse --> UpdateBody["BodyModel 更新（関節角・FK・カメラ行列・転倒判定）"]
    UpdateBody --> HasSee{"視覚 See が含まれるか？<br/>60ms ごと"}

    HasSee -- "Yes" --> UpdateVis["カメラ基準の極座標をフィールド座標へ変換<br/>自己位置推定を更新"]
    HasSee -- "No" --> Predict["オドメトリ・速度モデルで世界モデルを予測補間"]

    UpdateVis --> Hear["hear を反映（味方の位置・ボール・転倒状態）"]
    Predict --> Hear

    Hear --> CheckFall{"転倒しているか？<br/>または起き上がり中か？"}

    CheckFall -- "Yes" --> GetUp["起き上がりスキル（KeyframeSkill）を継続実行"]
    CheckFall -- "No" --> CheckMode{"プレイモード判定"}

    CheckMode -- "BeforeKickOff / Goal_*" --> Beam["beam 指令を生成<br/>＋立ち姿勢スキル"]
    CheckMode -- "PlayOn / KickOff / SetPlay" --> Decide["DecisionMaker が最適スキルを選択<br/>（経路計画・Walk・Kick 等）"]

    GetUp --> PID["JointController で目標角度 deg → 角速度 rad/s へ変換<br/>最大速度・可動域でクランプ"]
    Beam --> PID
    Decide --> PID

    PID --> BuildSExp["エフェクタ S 式を組み立て<br/>全関節の速度 ＋ beam / say ＋ 末尾に syn"]
    BuildSExp --> Send["サーバーへ 1 フレーム送信"]
    Send --> Draw["（任意）RoboViz へデバッグ描画送信"]
    Draw --> End(["次サイクルへ待機"])
```

- 転倒判定は**プレイモードに関係なく最優先**で評価する（ただし `beam` 可能な `BeforeKickOff` / `Goal_*` 中に転倒している場合は、起き上がらず `beam` で姿勢リセットする実装が王道）。
- `beam` を送るサイクルでも関節指令は必ず送る（関節速度はサーバー側で保持されるため）。
- `say` は時分割で自分の番のサイクルだけ付与する（[specification §1.7](./specification.md#17-チーム通信say--hear)）。

---

## 5. シーケンス図（モジュール間コミュニケーション）

通常プレイ中（`PlayOn`・非転倒時）の 1 サイクルにおけるオブジェクト間のメッセージ交換を示す。  
（※ 転倒中・起き上がり中、および `beam` 送信サイクルでは `DecisionMaker` のスキル選択をスキップして所定のスキルを実行する）

```mermaid
sequenceDiagram
    participant Srv as rcssserver3d
    participant RT as AgentRuntime
    participant Parser as SExpParser
    participant Body as BodyModel
    participant World as WorldModel
    participant DM as DecisionMaker
    participant Exec as SkillExecutor
    participant PID as JointController
    participant RV as RoboVizDrawer

    Srv->>RT: TCP 受信（4B 長 ＋ S 式）
    RT->>Parser: Parse(rawSExp)
    Parser-->>RT: Perception

    RT->>Body: Update(Perception)
    RT->>World: Update(Perception, Body)

    RT->>DM: SelectSkill(World, Body)
    DM-->>RT: ISkill（Walk / Kick / GetUp 等）

    RT->>Exec: Execute(ISkill, World, Body)
    Note over Exec: 実行中スキルが割り込み不可なら継続
    Exec-->>RT: JointTargets（目標角度 deg）

    RT->>PID: ComputeVelocities(Body.CurrentAngles, JointTargets)
    PID-->>RT: EffectorVelocities（角速度 rad/s）

    RT->>Srv: TCP 送信（エフェクタ S 式 ＋ syn）
    RT--)RV: UDP 送信（推定位置・目標線など）
```

---

## 6. 設計上のお作法・原則

1. **1 受信 ＝ 1 送信を厳守する**: 20ms のリアルタイム周期に間に合わせるため、1 サイクル内に重いブロッキング処理（ファイル I/O・同期的な学習・長時間の探索）を入れない。FCP の A* も計算時間の上限を持っている。
2. **「60ms の視覚」をモデル層に吸収する**: 意思決定層やスキル層が「今フレームに `See` が来たか」を気にしなくて済むよう、`WorldModel` が常に最新の推定値と信頼度（最終観測からの経過時間）を提供する。
3. **単位と符号の変換を最下層に閉じ込める**: スキル層は直感的な「目標関節角度（deg）」だけを返し、`JointController` が角速度指令（**rad/s**、P/PD 制御＋最大速度・可動域クランプ）に変換する。左右対称性の符号補正（`rlj2`, `rlj6`, `raj2`, `laj3`, `laj4`）は通信・パーサ層境界（`SExpParser` / `EffectorBuilder`）に一元化する。
4. **座標系を自チーム基準に正規化する**: 右サイドのときはランドマーク座標を反転し、以降のすべての層が「自陣ゴール = −x」で考えられるようにする。
5. **意思決定層から物理詳細を隠す**: `DecisionMaker` は `(x, y)` 座標とスキル選択だけを扱い、関節名や逆運動学を知らない構成にする。これにより戦略の変更・差し替えが容易になる。
6. **スキルは差し替え可能なインターフェースにし、割り込み規則を明示する**: 歩行やキックを `ISkill` で抽象化しておけば、最初はキーフレームや簡易歩行で動かし、後から逆運動学エンジンや RL（ONNX モデル推論）へ無痛で差し替えられる。起き上がりなど中断不可のスキルは `SkillExecutor` が保護する。
7. **ロボットタイプをデータとして扱う**: 関節数・可動域・リンク長・beam 高さを `RobotType` に集約し、コードに Type 0 前提の定数を散らさない。
8. **出力先を差し替え可能にする**: スキル層の出力を「関節速度」と「FatProxy 指令」のどちらにも切り替えられるようにしておくと、意思決定層だけを先に検証できる。
