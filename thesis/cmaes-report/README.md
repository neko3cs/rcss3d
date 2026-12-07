# cmaes-report

## ビルド

依存: LuaLaTeX / `latexmk` / `jlreq` / LuaTeX-ja / 原ノ味フォント / PGF・TikZ（WSL / MacTeX 共通）

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

出力先: `build/main.pdf`

## 版と実験記録

初版の PDF は [published/cmaes-report_20261204.pdf](published/cmaes-report_20261204.pdf)。
ソースは第 2 版の草稿です。実験ログと照合後、改訂日を確定し、日付付きの別 PDF を `published/` に追加します。

学習曲線（世代ごとの最良・平均・σ）と停止世代の集計には、別 PC の
`runs/cmaes/v2/` と `runs/cmaes/v3/` に保存された `curve.csv`、`generations.jsonl`、`summary.json` を使用します。
付録を確定する際は、実際の実行コマンドと `environment.txt` も照合します。
