# ppo-onnx-report

## ビルド

依存: LuaLaTeX / `latexmk` / `jlreq` / LuaTeX-ja / 原ノ味フォント / PGF・TikZ（WSL / MacTeX 共通）

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

出力先: `build/main.pdf`
