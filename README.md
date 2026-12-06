# rcss3d

RoboCup Soccer Simulation 3D（SimSpark / `rcssserver3d`）の実験場リポジトリです。  
シミュレータ・3D ビューア・エージェントを動かしながら、気が向いたときに少しずつ検証・開発を進めていきます。

## ドキュメント

| ドキュメント | 内容 |
| --- | --- |
| [RCSS3D 概要・最新トレンド](docs/overview.md) | リーグの意義・仕組み・最近の流行（DRL / MuJoCo 移行 / 強豪チーム・国内動向） |
| [エージェント共通仕様書](docs/specification.md) | 通信プロトコル・関節仕様・機能一覧・ステートマシン図・実装ロードマップ |
| [王道アーキテクチャ設計](docs/architecture.md) | 6 層設計（パッケージ図・クラス図・アクティビティ図・シーケンス図） |
| [環境構築・実行手順](docs/setup.md) | Docker / RoboViz / .NET 11 エージェントのセットアップ・実行手順 |
| [RoboViz の使い方](docs/roboviz.md) | 起動方法・ポート `3200` 設定・ショートカット一覧 |
| [ベースコード比較](docs/base-codebases.md) | Python / C++ / Java の代表的な公開ベースコード比較 |
| [学習手法・ツール調査](docs/learning.md) | 学習項目・アルゴリズム（CMA-ES / PPO / MARL）・ツール・.NET 組み込み方針 |
| [論文・技術レポート一覧](docs/papers.md) | 実験レポートの完成版 PDF リンク集（CMA-ES / PPO+ONNX など） |

## ディレクトリ構成

```text
.
├── Makefile          # サーバー・RoboViz・エージェントの起動・ビルド・テスト
├── docs/             # セットアップ手順・ツール使い方・調査ドキュメント
├── thesis/           # 実験レポート（LaTeX 等）
└── src/
    ├── agents/       # .NET 11 エージェント実装（Rcss3d.Agent）
    ├── server/       # シミュレータサーバー・サンプルエージェント用 Docker Compose
    └── tools/        # 関連ツール・解析スクリプト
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

### 3. .NET 11 エージェントを起動

別ターミナルで以下を実行します（`src/agents/Rcss3d.Agent`）。

```bash
# 単体起動（デフォルト: team=FC-neko3cs, unum=2）
make agent

# 1vs1 サッカー対戦（別ターミナルで 2 チーム起動）
make agent AGENT_ARGS="--team FC-neko3cs --unum 1 --soccer --beam -1.5 0 0"
make agent AGENT_ARGS="--team Opponent --unum 1 --soccer --beam -1.5 0 0"

# 11vs11 サッカー対戦（計 22 体を一括起動）
make match-11v11
```

RoboViz 画面で **`K`** キーを押すとキックオフします。  
ビルド・テストのみ実行する場合は `make agent-build` / `make agent-test` を使用します。オプション一覧や詳細なセットアップ手順は [docs/setup.md](docs/setup.md) を参照してください。

### 停止

- **エージェント / RoboViz**: 実行中のターミナルで `Ctrl + C`（または RoboViz ウィンドウを閉じる）
- **サーバー（Docker）**: ターミナルで `Ctrl + C`、または `make stop`

> **Note:** `rcssserver3d` は 1 試合につき 2 チームまでしか登録できないため、別チーム名のエージェントへ切り替える際はサーバーコンテナを再起動してください。
