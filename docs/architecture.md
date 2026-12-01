# RCSS3D エージェント王道アーキテクチャ設計（言語非依存）

Python（`FCPCodebase`）・C++（`utaustinvilla3d`）・Java（`magmaRelease`）の 3 ベースコードに共通して見られる、**Sense → Think → Act 型の 6 層アーキテクチャ**を言語非依存で整理した設計ドキュメントです。  
外部プロトコルや機能一覧・状態遷移は [docs/specification.md](./specification.md) を参照してください。

---

## 1. 既存 3 ベースコードとの対応表

| 設計レイヤー | 責務 | Python (`FCPCodebase`) | C++ (`utaustinvilla3d`) | Java (`magmaRelease`) |
| --- | --- | --- | --- | --- |
| **① 通信・パーサ** | TCP 送受信・S 式パース | `communication/` | `servercomm/`, `parser/` | `communication/` |
| **② 身体モデル** | 22 関節・FK/IK・転倒判定 | `world/Robot.py` | `bodymodel/`, `ikfast/` | `model/robotmodel/` |
| **③ 世界モデル** | 自己位置推定・ボール予測 | `world/`, `cpp/localization/` | `worldmodel/`, `particlefilter/`, `kalman/` | `model/worldmodel/` |
| **④ 意思決定** | 戦術・ロール・行動選択 | `agent/Agent.py` | `behaviors/strategy.cc` | `decision/` |
| **⑤ スキル・動作** | 歩行・起き上がり・キック | `behaviors/` | `skills/`, `utwalk/` | `decision/behavior/` |
| **⑥ モータ制御** | 目標角度 → 角速度変換 | `world/Robot.py` + `Server_Comm` | `bodymodel/` + `naobehavior` | `model/robotmodel/` + `communication/` |
| **横断機能** | 描画・チーム通信・数学 | `world/commons/Draw.py`, `math_ops/` | `rvdraw/`, `audio/`, `math/` | `util/`, `common/` |

---

## 2. パッケージ図（レイヤー構成と依存関係）

上位層（意思決定・スキル）は下位層（モデル・数学）を参照するが、**モデル層や通信層は上位の戦術ロジックに一切依存しない**一方向依存を保つ。

```mermaid
flowchart TD
    subgraph Runtime["runtime (実行ループ)"]
        AR["AgentRuntime"]
    end

    subgraph Comm["communication (通信・パーサ)"]
        SC["ServerClient"]
        SP["SExpParser"]
        EB["EffectorBuilder"]
    end

    subgraph Model["model (状態表現・推定)"]
        BM["BodyModel (FK / IK / 転倒判定)"]
        WM["WorldModel (自己位置・ボール・選手)"]
        LOC["Localization / Predictor"]
    end

    subgraph Decision["decision (意思決定・戦術)"]
        DM["DecisionMaker / Strategy"]
        ROLE["RoleAssignment / Formation"]
    end

    subgraph Skill["skill (行動・スキル実行)"]
        WALK["WalkSkill (歩行 / ONNX)"]
        KF["KeyframeSkill (起き上がり / キック)"]
        HEAD["HeadSkill (能動視覚)"]
    end

    subgraph Control["control (低レベル制御)"]
        PID["JointController (P / PD 制御)"]
    end

    subgraph Cross["cross-cutting (横断機能)"]
        DRAW["RoboVizDrawer (UDP 32769)"]
        RADIO["TeamComm (say / hear)"]
        MATH["Math / Geometry"]
    end

    AR --> Comm
    AR --> Model
    AR --> Decision
    AR --> Skill
    AR --> Control
    AR --> Cross

    WM --> BM
    WM --> LOC
    Decision --> WM
    Decision --> Skill
    Skill --> BM
    Skill --> WM
    Control --> BM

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
        -JointController controller
        -IRoboVizDrawer drawer
        +Run(host, port, teamName, unum)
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
        +double SimTime
        +GameState GameState
        +Map~JointId, float~ JointAngles
        +Vector3 Gyro
        +Vector3 Accel
        +List~VisionObject~ VisionObjects
        +List~HeardMessage~ HeardMessages
    }

    class BodyModel {
        +Map~JointId, float~ CurrentAngles
        +FallState FallState
        +Update(perception)
        +ComputeForwardKinematics()
        +SolveLegIK(targetPose)
    }

    class WorldModel {
        +Pose3D SelfPose
        +BallState Ball
        +List~PlayerState~ Teammates
        +List~PlayerState~ Opponents
        +GameState GameState
        +Update(perception, body)
    }

    class ILocalizer {
        <<interface>>
        +EstimatePose(vision, gyro, prevPose) Pose3D
    }

    class IDecisionMaker {
        <<interface>>
        +SelectSkill(world, body) ISkill
    }

    class ISkill {
        <<interface>>
        +string Name
        +IsReady(world, body) bool
        +Execute(world, body) JointTargets
        +IsFinished() bool
        +Reset()
    }

    class WalkSkill {
        +Execute(world, body) JointTargets
    }

    class KeyframeSkill {
        -List~KeyframeSlot~ slots
        +Execute(world, body) JointTargets
    }

    class JointController {
        +ComputeVelocities(currentAngles, targetAngles) Map~EffectorId, float~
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
    AgentRuntime --> JointController
    AgentRuntime --> IRoboVizDrawer
    SExpParser ..> Perception : creates
    WorldModel --> ILocalizer
    IDecisionMaker ..> ISkill : selects
    ISkill <|.. WalkSkill
    ISkill <|.. KeyframeSkill
```

---

## 4. アクティビティ図（1 サイクル 20ms の処理フロー）

```mermaid
flowchart TD
    Start(["20ms サイクル開始"]) --> Recv["サーバーから 1 フレーム受信"]
    Recv --> Parse["S 式を Perception へパース"]
    Parse --> UpdateBody["BodyModel 更新 (関節角・FK・転倒判定)"]
    UpdateBody --> HasSee{"視覚 (See) が含まれるか？\n(60ms / 3 周期に 1 回)"}

    HasSee -- "Yes" --> UpdateVis["視覚観測を反映 & 自己位置推定を更新"]
    HasSee -- "No" --> Predict["オドメトリ・速度モデルで世界モデルを予測補間"]

    UpdateVis --> CheckMode{"プレイモード判定"}
    Predict --> CheckMode

    CheckMode -- "BeforeKickOff 等" --> Beam["初期位置へ beam コマンド生成"]
    CheckMode -- "PlayOn / SetPlay" --> CheckFall{"転倒しているか？"}

    CheckFall -- "Yes" --> GetUp["起き上がりスキル (KeyframeSkill) を実行"]
    CheckFall -- "No" --> Decide["DecisionMaker が最適スキルを選択・実行\n(Walk / Kick / Keep 等)"]

    GetUp --> PID["JointController で目標角度 → 角速度へ変換"]
    Decide --> PID
    Beam --> BuildSExp["エフェクタ S 式を組み立て"]
    PID --> BuildSExp

    BuildSExp --> Send["サーバーへ 1 フレーム送信"]
    Send --> Draw["(任意) RoboViz へデバッグ描画送信"]
    Draw --> End(["次サイクルへ待機"])
```

---

## 5. シーケンス図（モジュール間コミュニケーション）

1 サイクル内での各オブジェクト間のメッセージ交換を示す。

```mermaid
sequenceDiagram
    participant Srv as rcssserver3d
    participant RT as AgentRuntime
    participant Parser as SExpParser
    participant Body as BodyModel
    participant World as WorldModel
    participant DM as DecisionMaker
    participant Skill as ISkill
    participant PID as JointController
    participant RV as RoboVizDrawer

    Srv->>RT: TCP 受信 (4B長 + S式)
    RT->>Parser: Parse(rawSExp)
    Parser-->>RT: Perception

    RT->>Body: Update(Perception)
    RT->>World: Update(Perception, Body)

    RT->>DM: SelectSkill(World, Body)
    DM-->>RT: ISkill (Walk / Kick / GetUp 等)

    RT->>Skill: Execute(World, Body)
    Skill-->>RT: JointTargets (目標角度)

    RT->>PID: ComputeVelocities(Body.CurrentAngles, JointTargets)
    PID-->>RT: EffectorVelocities (角速度)

    RT->>Srv: TCP 送信 (S式エフェクタ指令)
    RT--)RV: UDP 送信 (推定位置・目標線など)
```

---

## 6. 設計上のお作法・原則

1. **1 受信 ＝ 1 送信を厳守する**: 20ms のリアルタイム周期に間に合わせるため、1 サイクル内に重いブロッキング処理（ファイル I/O・同期的な学習・長時間の探索）を入れない。
2. **「60ms の視覚」をモデル層に吸収する**: 意思決定層やスキル層が「今フレームに `See` が来たか」を気にしなくて済むよう、`WorldModel` が常に最新の推定値と信頼度（最終観測からの経過時間）を提供する。
3. **「目標角度」と「角速度」の責務を分離する**: スキル層は直感的な「目標関節角度（deg）」だけを返し、最下層の `JointController` が一括して角速度指令（P/PD 制御＋クランプ）に変換する。
4. **意思決定層から物理詳細を隠す**: `DecisionMaker` は `(x, y)` 座標とスキル選択だけを扱い、関節名や逆運動学を知らない構成にする。これにより戦略の変更・差し替えが容易になる。
5. **スキルは差し替え可能なインターフェースにする**: 歩行やキックを `ISkill` で抽象化しておけば、最初はキーフレームや簡易歩行で動かし、後から逆運動学エンジンや RL（ONNX モデル推論）へ無痛で差し替えられる。
