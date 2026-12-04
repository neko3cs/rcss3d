# PPOとONNXによるRCSS3Dエージェントの二足歩行

左右対称性を使ったPPO、歩行位相クロック、解析的IKへの残差学習と.NETでのONNX推論をまとめた技術レポートです。

[完成版PDF（2026年12月4日）](published/ppo-onnx-report_20261204.pdf)

## PDFのビルド

LuaLaTeX、latexmk、jlreq、LuaTeX-ja、原ノ味フォント、PGF/TikZを使います。
WSLまたはMacTeXで、このディレクトリから実行します。

```sh
latexmk -lualatex -halt-on-error -outdir=build main.tex
```

PDFは `build/main.pdf` に生成されます。学習・評価・.NET起動の実行例は[付録](appendix.tex)に記載しています。
