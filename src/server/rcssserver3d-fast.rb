#
# rcssserver3d-fast.rb
#
# 学習・高速評価用のサーバー設定。
# イメージ同梱の rcssserver3d.rb をベースに、以下の点だけを変更している。
#   1. $agentSyncMode      = true  : エージェント同期モード（全エージェントのコマンド到着後に 1 ステップ進む）
#   2. $enableRealTimeMode = false : sparkSetupTimer() を呼ばず、リアルタイム待機なしで可能な限り高速に実行
#   3. $enableInternalMonitor = false : 内蔵モニター（描画）を使わない
#   (補) $threadedAgentControl = false : 同期モードでモニター接続時に libruby が segfault するのを回避
#   4. RuleHalfTime を実質無制限にし、高速実行中に GameOver へ到達しないようにする
# 使い方: make server-fast（src/server/compose.fast.yaml を重ねて起動）
#

# toggle log file recording
$recordLogfile = false

# toggle the internal monitor
$enableInternalMonitor = false

# toggle the real time mode
$enableRealTimeMode = false

# agent sync mode: spark.rb の sparkSetupServer() が参照するため、呼び出し前に設定する
$agentSyncMode = true

# AgentControl をシングルスレッド化（同期モードで別スレッドから Ruby が呼ばれ segfault するのを避ける）
$threadedAgentControl = false

sparkSetupServer()
sparkSetupInput()

if ($enableRealTimeMode)
  sparkSetupTimer()
end

# setup default input bindings
run "scripts/bindings.rb"

# setup default materials common to all simulations
run "scripts/materials.rb"

sparkResetLogging()
sparkLogErrorToCerr()

run "naosoccersim.rb"

# 高速実行ではシミュレーション時間が数十秒の実時間で既定のハーフタイム（5 分 x 2）を超え、
# GameOver に張り付いてエピソードを開始できなくなる。モニターポート側でエピソードを管理する前提で
# ハーフタイムを実質無制限にする（addSoccerVar は同名変数を上書きする）。
addSoccerVar('RuleHalfTime', 24.0 * 60 * 60)
