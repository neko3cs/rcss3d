# 環境構築メモ（Apple Silicon Mac）

Apple Silicon Mac 上で **SimSpark (`rcssserver3d`)**、**RoboViz**、および各種エージェントを動かすためのセットアップ手順です。

## 前提ツール

- **Docker**（Docker Desktop または OrbStack）
- **Java 17+**（Temurin 等、RoboViz v2.x の実行に必要）
- **Python 3** / **`uv`**
- **Homebrew `gsl`**（`FCPCodebase` などの C++ モジュールをビルドする場合）
  ```bash
  brew install gsl
  ```

---

## 1. シミュレータサーバー（`rcssserver3d`）

公式 Docker イメージを `linux/amd64` エミュレーションで動かします。

```bash
docker pull --platform linux/amd64 rcss3d/rcssserver3d:latest
```

起動はルートディレクトリの `make server`（または直接 `docker run`）で行います。

---

## 2. 3D ビューア（RoboViz）

- **配布元**: [magmaOffenburg/RoboViz Releases](https://github.com/magmaOffenburg/RoboViz/releases)
- **使用バージョン**: v2.1.1（`RoboViz-macOS.zip`）

### 配置手順

1. 上記リリースページから `RoboViz-macOS.zip` をダウンロードして展開する。
2. 展開された `RoboViz.app` を `/Applications/` フォルダへ移動する。
3. 起動方法・ショートカットは [roboviz.md](./roboviz.md) を参照。

---

## 3. 外部チームのベースコード（`third_party/`）

比較・検証用の外部ベースコードは `.gitignore` 対象の `third_party/` にクローンして試します。

### 参考：FC Portugal (`FCPCodebase`) の macOS 向けビルドメモ

`third_party/FCPCodebase` に `m-abr/FCPCodebase` をクローンした場合の調整ポイントです。

- **Python 環境**: `FCPCodebase/.venv` に `numpy==1.26.4`（`np.math` 参照のため `<2` が必要）と `pybind11` を導入
- **macOS (Clang) 向け C++ ビルド修正**:
  - `cpp/*/Makefile` に `-undefined dynamic_lookup` を追加
  - `cpp/a_star/a_star.cpp` の可変長配列初期化を `std::vector<float>` に変更
  - `cpp/localization/Makefile` に `-std=c++14 -Wno-c++11-narrowing` および Homebrew の GSL パス（`/opt/homebrew/include`, `/opt/homebrew/lib`）を追加
