# CMA-ESによる動作パラメータ最適化レポート

RCSS3Dの歩行・キック・起き上がりに対するCMA-ESの適用方法と、type 0での評価をまとめた技術レポートです。

## PDFのビルド

LuaLaTeX、latexmk、jlreq、LuaTeX-ja、原ノ味フォント、PGF/TikZを使います。
WSLとMacTeXで同じソースを使い、このディレクトリから次を実行します。

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

PDFは `build/main.pdf` に生成されます。
