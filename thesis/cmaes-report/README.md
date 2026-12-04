# CMA-ESによる動作パラメータ最適化レポート

RCSS3Dの歩行・キック・起き上がりに対するCMA-ESの適用方法と、type 0での評価をまとめた技術レポートです。

## PDFのビルド

LuaLaTeX、latexmk、jlreq、LuaTeX-ja、原ノ味フォント、PGF/TikZを使います。
WSLとMacTeXで同じソースを使い、このディレクトリから次を実行します。

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

PDFは `build/main.pdf` に生成されます。

## 実験の追試

[付録のソース](appendix.tex)にタスクの初期配置、試合指標、PowerShellでの再実行例を掲載しています。
探索例の初期点・乱数シード等は、当時の実行引数が確認できなかった箇所を補うための例示値です。

起き上がりの固定候補は [追試用JSON](data/getup_candidate_type0.json) に収録しています。
.NETエージェントをビルドし、高速評価用サーバーを起動したうえで、リポジトリのルートから実行します。

```powershell
uv run --locked --project src/tools python thesis/cmaes-report/replay_single.py getup
```

既定値と候補を各3回評価し、1試行につき1行のJSONでスコアと指標を出力します。
歩行とキックの再評価には引数 `walk`、`kick` を使います。
