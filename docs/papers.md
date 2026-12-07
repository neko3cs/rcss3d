# 論文・技術レポート一覧

本リポジトリの実験・検証結果をまとめた技術レポート（PDF）のリンク集です。  
各レポートの LaTeX ソースおよびビルド手順は `thesis/` 配下に格納しています。

---

## 一覧

| 公開日 | タイトル | PDF | ビルド手順 |
| --- | --- | --- | --- |
| 2026-12-07 | [CMA-ESによるRCSS3Dエージェントの動作パラメータ最適化](#cma-esによるrcss3dエージェントの動作パラメータ最適化) | [第2版PDF](../thesis/cmaes-report/published/cmaes-report_20261207.pdf) | [thesis/cmaes-report](../thesis/cmaes-report/README.md) |
| 2026-12-04 | [CMA-ESによるRCSS3Dエージェントの動作パラメータ最適化](#cma-esによるrcss3dエージェントの動作パラメータ最適化) | [初版PDF](../thesis/cmaes-report/published/cmaes-report_20261204.pdf) | [thesis/cmaes-report](../thesis/cmaes-report/README.md) |
| 2026-12-04 | [PPOとONNXによるRCSS3Dエージェントの二足歩行](#ppoとonnxによるrcss3dエージェントの二足歩行) | [PDF](../thesis/ppo-onnx-report/published/ppo-onnx-report_20261204.pdf) | [thesis/ppo-onnx-report](../thesis/ppo-onnx-report/README.md) |

---

## 各レポートの概要

### CMA-ESによるRCSS3Dエージェントの動作パラメータ最適化

- **サブタイトル**: 歩行・キック・起き上がりの設計と評価
- **第2版（2026年12月7日）**: [cmaes-report_20261207.pdf](../thesis/cmaes-report/published/cmaes-report_20261207.pdf)
- **初版（2026年12月4日）**: [cmaes-report_20261204.pdf](../thesis/cmaes-report/published/cmaes-report_20261204.pdf)
- **ビルド手順**: [thesis/cmaes-report/README.md](../thesis/cmaes-report/README.md)

RCSS3D のヒューマノイドエージェント（type 0）を対象に、共分散行列適応進化戦略（CMA-ES）を用いて歩行・キック・起き上がりの動作パラメータを探索・評価した技術レポートです。  
既存の動作制御に外部 JSON で候補パラメータを与え、モニター接続の時系列データによる単体評価・再評価と、3 対 3 の試合指標をまとめています。

- **追試・関連ファイル**:
  - タスクの初期配置・試合指標・PowerShell での再実行例: [appendix.tex](../thesis/cmaes-report/appendix.tex)（探索例の初期点・乱数シード等は、当時の実行引数が確認できなかった箇所を補う例示値）
  - 起き上がりの固定候補: [getup_candidate_type0.json](../thesis/cmaes-report/data/getup_candidate_type0.json)
  - 実行条件・採点処理: [episodes.py](../src/tools/cmaes/episodes.py) / [evaluators.py](../src/tools/cmaes/evaluators.py)

### PPOとONNXによるRCSS3Dエージェントの二足歩行

- **サブタイトル**: 左右対称性と解析的逆運動学を用いた残差学習
- **公開日**: 2026年12月4日
- **PDF**: [ppo-onnx-report_20261204.pdf](../thesis/ppo-onnx-report/published/ppo-onnx-report_20261204.pdf)
- **ビルド手順**: [thesis/ppo-onnx-report/README.md](../thesis/ppo-onnx-report/README.md)

NAO モデルを対象に、左右対称性拡張 PPO・歩行位相クロック・解析的逆運動学（IK）歩行への残差学習を組み合わせた二足歩行方策を学習し、ONNX 経由でエージェント（ONNX Runtime）に組み込んだ技術レポートです。  
各段階の改善、学習速度、歩行性能（前進距離・横ずれ・停止指令）、推論時間の測定条件と結果をまとめています。

- **追試・関連ファイル**:
  - 学習・評価・エージェント起動の実行例: [appendix.tex](../thesis/ppo-onnx-report/appendix.tex)

---

## 新しいレポートの追加方法

1. `thesis/<report-name>/published/` に完成版 PDF を配置します（例: `<report-name>_YYYYMMDD.pdf`）。
2. 本ページの一覧テーブルと「各レポートの概要」にエントリを追加します。
