# rcss3d

RoboCup Soccer Simulation 3D（SimSpark / `rcssserver3d`）の実験場リポジトリです。  
シミュレータ・3D ビューア・エージェントを動かしながら、気が向いたときに少しずつ検証・開発を進めていきます。

## ドキュメント

| ドキュメント | 内容 |
| --- | --- |
| [RCSS3D 概要・最新トレンド](docs/overview.md) | リーグの意義・仕組み・最近の流行（DRL / MuJoCo 移行 / 強豪チーム・国内動向） |
| [エージェント共通仕様書](docs/specification.md) | 通信プロトコル・関節仕様・機能一覧・ステートマシン図・実装ロードマップ |
| [王道アーキテクチャ設計](docs/architecture.md) | 6 層設計（パッケージ図・クラス図・アクティビティ図・シーケンス図） |
| [環境構築](docs/setup.md) | Docker / RoboViz の入手・配置 / 依存関係 |
| [RoboViz の使い方](docs/roboviz.md) | 起動方法・ポート `3200` 設定・ショートカット一覧 |
| [ベースコード比較](docs/base-codebases.md) | Python / C++ / Java の代表的な公開ベースコード比較 |

## ディレクトリ構成

```text
.
├── Makefile          # サーバー・RoboViz・エージェントの起動・ビルド・テスト
├── docs/             # セットアップ手順・ツール使い方・調査ドキュメント
├── notes/            # 調査・実験メモ（LaTeX 等）
├── src/
│   ├── agents/       # エージェント実装（.NET 11 版 Rcss3d.Agent、wave_agent.py 等）
│   ├── server/       # シミュレータサーバー・サンプルエージェント用 Docker Compose
│   └── tools/        # 関連ツール・解析スクリプト
└── third_party/      # (gitignored) 検証用の外部チームベースコード置き場
```

## クイックスタート

事前に Docker（Docker Desktop / OrbStack）を起動しておきます。

### 1. シミュレータサーバー（`rcssserver3d`）を起動

```bash
make server
```

### 2. 3D ビューア（RoboViz）を起動

別ターミナルで以下を実行します。

```bash
make roboviz
```

### 3. エージェントを起動

目的に応じていずれかを実行します。

- **.NET 11 エージェント（`src/agents/Rcss3d.Agent`）**
  ```bash
  make agent
  ```
  オプション指定例: `make agent AGENT_ARGS="--unum 3 --team MyTeam"`  
  ビルド・テストのみ実行する場合: `make agent-build` / `make agent-test`
- **簡易手振りデモ（`src/agents/wave_agent.py`）**
  ```bash
  make wave
  ```
- **SimSpark 同梱の最小デモ（`rcssagent3d`）**
  ```bash
  make demo-agent
  ```
- **FC Portugal ベースコード（`third_party/FCPCodebase` を配置している場合）**
  ```bash
  cd third_party/FCPCodebase && .venv/bin/python Run_One_vs_One.py -i 127.0.0.1 -p 3100 -m 3200 -u 2
  ```
  RoboViz 画面で **`K`** キーを押すとキックオフします。

### 停止

- **エージェント / RoboViz**: 実行中のターミナルで `Ctrl + C`（または RoboViz ウィンドウを閉じる）
- **サーバー（Docker）**: ターミナルで `Ctrl + C`、または `make stop`

> **Note:** `rcssserver3d` は 1 試合につき 2 チームまでしか登録できないため、別チーム名のエージェントへ切り替える際はサーバーコンテナを再起動してください。
