# FatProxy 戦術・フォーメーション最適化（`src/tools/tactics/` ⇔ `TacticsParameters`）

> 全体像や手法の解説は [学習ガイド（docs/learning.md）](../learning.md) を参照してください。

チーム戦術係数（`--tactics-params <json>`）を、`--fat-proxy` の 3vs3〜11vs11 自己対戦で CMA-ES 最適化します。依存は既存の `--group cmaes`（`cma`）のみです。

---

## 1. 使い方

```bash
make agent-build && make server-fast     # サーバーを起動したまま別ターミナルで以下を実行
make tactics-compare TACTICS_ARGS="--players 3 --duration 10 --matches 6 --out runs/tactics/smoke.json"
make tactics-cmaes TACTICS_ARGS="--generations 10 --players 3 --duration 45 --opponent-mode selfplay --swap-sides"
make server-fast-detached               # 長時間学習: バックグラウンドで起動し、落ちたら自動で作り直す
make tactics-cmaes TACTICS_ARGS="--generations 12 --players 3 --duration 30 --swap-sides --repeats 2 --restart-server-cmd 'make server-fast-detached'"
make tactics-compare TACTICS_ARGS="--left-params runs/tactics/best_params.json --matches 4"   # 右未指定は既定値と対戦
make agent AGENT_ARGS="--soccer --tactics-params runs/tactics/best_params.json"
```

### 運用上のポイント・復旧機能

- 学習前に既定値同士の 3 対 3 を連続実行し、`compare --out` の試合別 `elapsed_sim_time` と `samples` で試合時間とボール位置の観測数を確認します。戦術ツールは試合ごとに選手を接続し直します。別のツールで使用したサーバーは、チーム名と左右の割り当てを初期化するため再起動します。
- 試合中にモニターとの接続が切れるか、シミュレーション時刻が進まなくなった場合は、その試合の途中経過を適応度に使わず処理を終了します。
- `rcssserver3d` は選手の切断時に反則判定（`SoccerRuleAspect::AnalyseChargingFouls`）で segfault することがあり、3 対 3 で約 170 試合に 1 回落ちました。長時間の学習では `--restart-server-cmd 'make server-fast-detached'` を付け、試合やサーバーの作り直しが失敗したら、作り直して同じ試合を最初からやり直します（`--match-retries`、既定 2 回。`--restart-server-cmd` なしでは指定できません）。サーバーはこのコマンドで起動しておきます。
- 世代ごとに `checkpoint.pkl` を保存します。処理が止まった場合は同じ引数に `--resume` を付けると、中断した世代の最初から再開します。個体数・σ0・シード・対戦方式・`--repeats`・試合条件（人数・試合時間・FatProxy の有無）・ベースライン（`--init-params`）が異なると拒否し、チェックポイントより後に書かれた `generations.jsonl` の行と `best_params.json` はチェックポイント時点へ戻します。
- 試合ごとの適応度のばらつきが大きいため（同じパラメータ同士でも 1 試合で −0.1〜3.0）、`--repeats N` で 1 評価あたりの対戦を N 回（`--swap-sides` なら 2N 試合）に増やして平均します。
- 成果物は `runs/tactics/`（`generations.jsonl` / `best_params.json` / `summary.json`、CMA-ES 側と同形式）に保存されます。
- `--opponent-mode fixed`（既定）は相手をベースライン固定、`selfplay` は世代の最良が相手に勝ち越したら相手を更新します（スコアは世代間で比較不能になります）。`--swap-sides` は左右入れ替え戦も行って平均します。
- `--no-fat-proxy` で通常モード（関節制御）、`--proxy-mode direct` で既存の外部 FatProxy（`--agent-port`）へ直結します。

---

## 2. 探索する 18 パラメータ（`space.py`、`TacticsParameters.cs` と一致）

| グループ | キー（既定値 / 範囲） |
| --- | --- |
| 基準位置オフセット (m) | `defenderBaseXOffset` / `supporterBaseXOffset` / `forwardBaseXOffset`（0 / −3〜3） |
| ボール追従比率 | `defenderShiftX` 0.5, `defenderShiftY` 0.35, `supporterShiftX` 0.65, `supporterShiftY` 0.45, `forwardShiftX` 0.8, `forwardShiftY` 0.4（X は 0〜1.2、Y は 0〜1）、`goalkeeperShiftY` 0.1（0〜0.5） |
| チェイサー選出 | `fallenPenalty` 3.0（0〜10） |
| シュート・パス判定 | `laneBlockRadius` 0.8（0.2〜2.5）、`shotBlockCheckDistance` 4.0（1〜12）、`passMinDistance` 1.5（0.5〜5）、`passMaxDistance` 8.0（3〜15）、`passMinAdvance` 1.0（−2〜5） |
| シュート射程・ドリブル進路 (m) | `shootMaxDistance` 8.0（2〜20）、`dribbleLookAhead` 2.0（0.5〜6） |

`decode` は `passMinDistance < passMaxDistance` を満たすよう補正します（エージェント側のクロス検証エラー防止）。

---

## 3. ビルトイン FatProxy ブリッジ（`fat_proxy.py`）

同梱の `rcssserver3d` には外部 FatProxy がないため、`FatProxyBridge` がエージェント接続ごとにサーバー（3100）へ中継し、`(proxy dash|kick ...)` だけを解釈して差し替えます。

- `dash`（前後・左右は % [−100, 100]、旋回は胴体基準の目標方向 deg）: モニター（3200）の最新位置から 20 ms 後の姿勢を計算して `(agent ... (move x y z yaw))` を送ります。
- `kick`（強さ [0, 10]、胴体基準の方向 deg、仰角 deg）: ボールが 0.6 m 以内でクールダウン外のときだけ `(ball (pos ...) (vel ...))` で初速を与えます。右チームはチーム基準の向きを +180° してサーバー座標へ変換します。
- 簡易モデルであり物理的な歩行・キックの再現ではありません。戦術係数の相対比較用で、実機の挙動とは差があります。
- 適応度（`evaluator.py`）は得点差を主軸に、平均ボール x・敵陣滞在率・ゴール接近度で 0-0 でも勾配を与えます（左チーム視点、`FitnessWeights` で重み調整）。
