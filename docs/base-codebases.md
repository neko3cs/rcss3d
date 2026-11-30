# ベースコード候補の比較メモ

RoboCup 3D Soccer Simulation で公開されている代表的な 3 つのベースコード（Python / C++ / Java）の比較メモです。  
比較・検証時は `.gitignore` 対象の `third_party/` にクローンして試します。

## 比較一覧

| チーム / リポジトリ | 言語 | 入手先 | 行動ロジックの主な入口 | 特徴 |
| --- | --- | --- | --- | --- |
| **FC Portugal** (`FCPCodebase`) | Python (+ 一部 C++) | https://github.com/m-abr/FCPCodebase | `agent/Agent.py` | 一番とっつきやすい。`move()` / `kick()` 等の高レベル API が揃っており、戦略や強化学習の実験がしやすい |
| **UT Austin Villa** (`utaustinvilla3d`) | C++ | https://github.com/LARG/utaustinvilla3d | `behaviors/strategy.cc`, `behaviors/naobehavior.cc` | 従来の RoboCup 3D 王道構成（FUT-K に近い手触り）。C++ で高速な反面、CMake ビルドや関連モジュール数が多め |
| **magmaOffenburg** (`magmaRelease`) | Java (Maven) | https://github.com/magmaOffenburg/magmaRelease | `magmaagent/` 配下の `DecisionMaker` 系クラス | RoboViz 開発元チーム。マルチモジュール構成で設計が綺麗だが、クラス階層が深くちょっとした改造には慣れが必要 |

---

## 各ベースコードのポイント

### 1. FC Portugal (`FCPCodebase`) — Python (+ 一部 C++)

```bash
git clone --depth 1 https://github.com/m-abr/FCPCodebase.git third_party/FCPCodebase
```

- `agent/Agent.py`（約 270 行）が行動決定の入口で、`self.move((x, y))` や `self.kick(direction)` を使って直感的に戦略を書ける。
- 歩行や自己位置推定などの下回りが抽象化されているため、「まずは気軽に色々試すプレイグラウンド」に最も向いている。
- **11対11 実行時の注意**: `Run_Full_Team.py` は 1 プロセスで 11 体を逐次処理するため、リアルタイム実行ではステップ落ちによる自己衝突（`self collision!`）が起きやすい。11対11 は `start.sh` のように `Run_Player.py ... -D 0 &` で 1 体 1 プロセス並列起動する。

### 2. UT Austin Villa (`utaustinvilla3d`) — C++

```bash
git clone --depth 1 https://github.com/LARG/utaustinvilla3d.git third_party/utaustinvilla3d
```

- `worldModel` からボール・選手位置を参照し、`behaviors/strategy.cc` で `goToTarget()` や `kickBall()` を選択する伝統的な C++ 構成。
- 歩行エンジン（`utwalk/`）、逆運動学（`ikfast/`）、パーティクルフィルタ（`particlefilter/`）、カルマンフィルタ（`kalman/`）まで一式が揃っている。
- 実行速度が高く、11対11 でもステップ落ちしにくい。

### 3. magmaOffenburg (`magmaRelease`) — Java

```bash
git clone --depth 1 https://github.com/magmaOffenburg/magmaRelease.git third_party/magmaRelease
```

- Maven Wrapper（`mvnw` / `mvnw.cmd`）が同梱されており、OS を問わずビルドしやすい。
- `base` / `common` / `kdolib` / `magmaagent` / `util` のマルチモジュール構成で、オブジェクト指向設計の参考にもなる。
