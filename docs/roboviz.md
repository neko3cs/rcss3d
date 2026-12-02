# RoboViz 起動・操作メモ

**RoboViz**（v2.1.1）を起動して `rcssserver3d` へ接続するためのメモです。

## 起動方法

### 1. コマンドラインから起動（推奨）

```bash
# macOS
/Applications/RoboViz.app/Contents/MacOS/launcher --serverPort=3200

# Windows（リポジトリ直下の RoboViz/ に展開した場合）
RoboViz\bin\roboviz.bat --serverPort=3200
```

ルートディレクトリから `make roboviz` でも起動できます（macOS / Windows 共通）。

> **Note:** RoboViz v2.x のデフォルトポートは MuJoCo 版（`rcssservermj`）向けの `60001` です。`rcssserver3d` に接続する際はポートを `3200` にする必要があります。

### 2. 設定ファイルでデフォルトポートを `3200` に固定する

`/Applications/RoboViz.app` を Finder や Spotlight から直接開いたときも自動で `3200` に繋ぎたい場合は、RoboViz の設定ファイル（`~/.roboviz/config.txt`）の `Default Server` を変更します。

```text
Default Server : localhost:3200
```

- `~/.roboviz/config.txt` は RoboViz を一度起動すると生成されます。
- RoboViz の GUI 設定画面（Server 設定）からデフォルトサーバーのポートを `3200` に変更して保存することでも同じ設定が書き込まれます。
- 起動時に `--serverPort=3200` を指定した場合は、設定ファイルよりコマンドライン引数が優先されます。

---

## 主なショートカット操作

アプリ内で **`F1`** を押すと全ショートカット一覧を表示できます。

| カテゴリ | 操作 | 内容 |
| --- | --- | --- |
| 試合進行 | `K` / `J` | キックオフ（左チーム / 右チーム） |
| 試合進行 | `B` | ドロップボール |
| 試合進行 | `O` | プレイモード選択オーバーレイ（矢印 + `Enter`） |
| 試合進行 | `C` | サーバーへ再接続 |
| カメラ | 左ドラッグ | カメラ回転 |
| カメラ | `W` `A` `S` `D` / 矢印キー | カメラ移動（`Shift` で微調整） |
| カメラ | `1` 〜 `8` | プリセット視点へ切り替え |
| カメラ | `Space` | ボール自動追従 ON / OFF |
| プレイヤー | 左クリック | ロボット / ボールを選択 |
| プレイヤー | `E` / `V` | 選択中ロボットの三人称視点 / 一人称視点 |
| プレイヤー | `Ctrl` + 左クリック | 選択中オブジェクトをカーソル位置へワープ |
| 表示 | `F` | 2D フィールドオーバーレイ ON / OFF |
