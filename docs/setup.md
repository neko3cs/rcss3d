# 環境構築・実行手順（Apple Silicon Mac）

Apple Silicon Mac 上で **SimSpark (`rcssserver3d`)**、**RoboViz**、および **.NET エージェント（`src/agents/Rcss3d.Agent`）** をビルド・実行するための手順です。

## 前提ツール

- **Docker**（Docker Desktop または OrbStack）
- **Java 17+**（Temurin 等、RoboViz v2.x の実行に必要）
- **.NET 11 SDK**（`net11.0` ターゲットのビルド・テスト・実行に必要）
  ```bash
  brew install dotnet
  ```

> **Note:** `/usr/local/share/dotnet` に別バージョンの .NET SDK が入っており `DOTNET_ROOT` がそちらを向いている場合でも、`Makefile` の `make agent*` ターゲットはデフォルトで Homebrew 版（`/opt/homebrew/opt/dotnet/libexec`）を使用します。環境に応じて `AGENT_DOTNET_ROOT` / `AGENT_DOTNET_BIN` で上書きできます。

---

## 1. シミュレータサーバー（`rcssserver3d`）

公式 Docker イメージを `linux/amd64` エミュレーションで動かします。

```bash
docker pull --platform linux/amd64 rcss3d/rcssserver3d:latest
```

起動・停止はリポジトリルートで以下を実行します。

```bash
make server   # rcssserver3d を起動（TCP 3100 / Monitor 3200）
make stop     # コンテナを停止・削除
```

---

## 2. 3D ビューア（RoboViz）

- **配布元**: [magmaOffenburg/RoboViz Releases](https://github.com/magmaOffenburg/RoboViz/releases)
- **使用バージョン**: v2.1.1（`RoboViz-macOS.zip`）

### 配置・起動手順

1. 上記リリースページから `RoboViz-macOS.zip` をダウンロードして展開する。
2. 展開された `RoboViz.app` を `/Applications/` フォルダへ移動する。
3. 別ターミナルで以下を実行して起動する。
   ```bash
   make roboviz
   ```
4. ポート設定やショートカットの詳細は [roboviz.md](./roboviz.md) を参照。

---

## 3. .NET エージェント（`src/agents/Rcss3d.Agent`）

### ビルドとテスト

```bash
make agent-build   # ソリューションをビルド
make agent-test    # xUnit テストを実行
```

> **Note:** テストプロジェクトは `src/agents/global.json` で Microsoft.Testing.Platform を構成しているため、`dotnet test` を直接叩く場合はリポジトリルートではなく `src/agents/` から実行してください（通常は `make agent-test` を使用）。

### エージェントの起動

`make server` と `make roboviz` を起動した状態で、別ターミナルから実行します。

```bash
# デフォルト起動（team=FC-neko3cs, unum=2）
make agent

# オプションを指定して起動
make agent AGENT_ARGS="--team FC-neko3cs --unum 1 --soccer --beam -1.5 0 0"
```

### 1vs1 サッカー対戦を動かす例

2 つのターミナルで別々のチーム名を指定して起動します。

```bash
# ターミナル 1（左チーム）
make agent AGENT_ARGS="--team FC-neko3cs --unum 1 --soccer --beam -1.5 0 0"

# ターミナル 2（右チーム）
make agent AGENT_ARGS="--team Opponent --unum 1 --soccer --beam -1.5 0 0"
```

両チームが `BeforeKickOff` でフィールドに配置されたら、RoboViz 画面で **`K`** キーを押すとキックオフします。

### 11vs11 チーム対戦を動かす例

サーバーの異種タイプ制約（Type 0〜3 を自動配分）を満たした状態で 1 チーム 11 体、または 11vs11 の計 22 体を一括起動できます。

```bash
# 11vs11（FC-neko3cs 11 体 vs Opponent 11 体）を一括起動
make match-11v11

# 1 チーム分のみ起動（他チームと対戦させる場合）
make team TEAM=FC-neko3cs

# 人数を変えて試す例（3vs3）
make match-11v11 PLAYERS=3
```

`Ctrl + C` で起動した全エージェントをまとめて停止できます。

### 主な起動オプション（`AGENT_ARGS`）

| オプション | 既定値 | 内容 |
| --- | --- | --- |
| `--host <host>` / `--port <port>` | `127.0.0.1` / `3100` | `rcssserver3d` の接続先 |
| `--team <name>` | `FC-neko3cs` | チーム名（空白・括弧なしの ASCII） |
| `--unum <1-11>` | `2` | 背番号 |
| `--type <0-4>` | なし（標準 NAO） | 異種 NAO ロボットタイプ |
| `--beam <x> <y> <rot>` | `-2.0 0 0`（`--soccer` 未指定時） | `BeforeKickOff` 時の配置位置（自陣側 `x <= 0`）と向き（deg）。`--soccer` で未指定時はフォーメーション初期配置 |
| `--soccer` | 無効 | サッカー FSM（探索・アプローチ・回避・キック・チーム戦術・チーム通信、`--head-track` 自動有効） |
| `--fat-proxy` | 無効 | FatProxy モード（関節速度の代わりに `(proxy dash/kick ...)` を送信） |
| `--walk <fwd> <side> <turn>` | 無効 | IK 歩行テスト（各成分 `[-1, 1]`） |
| `--head-track` | 無効 | ボール追従・探索の首振りを有効化 |
| `--fall-test <front\|back\|left\|right>` | 無効 | 転倒・起き上がりの診断テスト |
| `--no-draw` / `--draw-host` / `--draw-port` | 有効 / `127.0.0.1` / `32769` | RoboViz デバッグ描画の制御 |
