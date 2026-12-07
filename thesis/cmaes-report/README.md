# cmaes-report

## ビルド

依存: LuaLaTeX / `latexmk` / `jlreq` / LuaTeX-ja / 原ノ味フォント / PGF・TikZ（WSL / MacTeX 共通）

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

出力先: `build/main.pdf`

## 版と実験記録

- 初版（2026年12月4日）: [published/cmaes-report_20261204.pdf](published/cmaes-report_20261204.pdf)
- 第 2 版（2026年12月7日）: [published/cmaes-report_20261207.pdf](published/cmaes-report_20261207.pdf)

第 2 版の学習曲線（`figures/learning-curves-v2.pdf`、`figures/learning-curves-v3.pdf`）および
停止世代・評価回数の集計は、`runs/cmaes/v2/` と `runs/cmaes/v3/` に保存された
`curve.csv`、`summary.json`、`environment.txt`、および実行スクリプトと照合して作成しました。
