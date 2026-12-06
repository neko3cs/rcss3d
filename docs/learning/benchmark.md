# 自動ベンチマーク・試合評価ランナー（`src/tools/benchmark/`）

> 全体像や手法の解説は [学習ガイド（docs/learning.md）](../learning.md) を参照してください。

戦術やスキルの改修前後・異なるバイナリや外部ベースコード（FCP / UT / Magma 等）を 11vs11（または任意人数）で複数試合自動対戦させ、勝率・得失点・敵陣滞在率・転倒回数・反則による強制移動回数を集計します（標準ライブラリのみ、モニターポート `3200` ベース）。

---

## 使い方

```bash
make agent-build && make server-fast
make benchmark BENCH_ARGS="--matches 5 --players 11 --half-duration 300"
make benchmark BENCH_ARGS="--left-args '--tactics-params runs/tactics/best_params.json' --matches 4 --players 3 --half-duration 45"
make benchmark BENCH_ARGS="--preset bench_preset.json --out-dir runs/benchmark"
```

- 既定では前後半（`--halves 2`）・奇数試合目で左右入れ替え（`--swap-sides`）を行い、すべて Team A 視点に正規化して `runs/benchmark/` へ `summary.json` / `matches.csv` / `summary.md` を出力します。
- 過去コミットのビルドや外部ベースコードは `--right-mode command --right-cmd "/path/to/bin --host {host} --port {port} --team {team} --unum {unum}"` や `--right-mode launch_script --right-cmd "/path/to/start.sh {host} {port} {team}"`、またはプリセット JSON（`left` / `right`）で指定できます。
