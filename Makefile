.PHONY: help server server-fast server-fast-detached stop roboviz demo-agent agent agent-build agent-test tools-test monitor-smoke cmaes cmaes-reeval tactics-cmaes tactics-compare benchmark rl-train rl-export rl-eval rl-fixtures team match-11v11

AGENT_SLN := src/agents/Rcss3d.Agents.slnx
AGENT_PROJ := src/agents/Rcss3d.Agent
TEAM ?= FC-neko3cs
OPPONENT ?= Opponent
PLAYERS ?= 11

ifeq ($(OS),Windows_NT)
  ifndef DOCKER
    DOCKER := $(shell powershell -NoProfile -Command "if (Get-Command docker -ErrorAction SilentlyContinue) { 'docker' } else { 'wsl docker' }")
  endif
  ROBOVIZ_BIN ?= RoboViz\bin\roboviz.bat
  AGENT_DOTNET_BIN ?= dotnet
  DOTNET := $(AGENT_DOTNET_BIN)
  AGENT_ENV :=
  LAUNCH_TEAM := powershell -NoProfile -ExecutionPolicy Bypass -File src/agents/launch-team.ps1
else
  DOCKER ?= docker
  ROBOVIZ_BIN ?= /Applications/RoboViz.app/Contents/MacOS/launcher
  AGENT_DOTNET_ROOT ?= /opt/homebrew/opt/dotnet/libexec
  AGENT_DOTNET_BIN ?= /opt/homebrew/bin/dotnet
  DOTNET := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) $(AGENT_DOTNET_BIN)
  AGENT_ENV := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) PATH="$(dir $(AGENT_DOTNET_BIN)):$$PATH"
  LAUNCH_TEAM := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) src/agents/launch-team.sh
endif

COMPOSE := $(DOCKER) compose -f src/server/compose.yaml
COMPOSE_FAST := $(COMPOSE) -f src/server/compose.fast.yaml
TOOLS_PROJ := src/tools
ONNX_FIXTURES := src/agents/Rcss3d.Agent.Tests/Fixtures

help: ## コマンド一覧を表示
ifeq ($(OS),Windows_NT)
	@powershell -NoProfile -Command "Get-Content -Encoding UTF8 '$(firstword $(MAKEFILE_LIST))' | Select-String '^([a-zA-Z0-9_-]+):.*?## (.*)$$' | ForEach-Object { '  {0,-14} {1}' -f $$_.Matches[0].Groups[1].Value, $$_.Matches[0].Groups[2].Value }"
else
	@grep -E '^[a-zA-Z0-9_-]+:.*?## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-14s %s\n", $$1, $$2}'
endif

server: ## rcssserver3d (Docker Compose) を起動
	$(COMPOSE) up

server-fast: ## rcssserver3d を学習・高速モード（同期・非リアルタイム）で起動
	$(COMPOSE_FAST) up

server-fast-detached: ## 高速モードの rcssserver3d をバックグラウンドで作り直して起動（tactics の --restart-server-cmd 用）
	$(COMPOSE_FAST) up -d --force-recreate rcssserver3d

stop: ## rcssserver3d (Docker Compose) を停止・削除
	$(COMPOSE) down

roboviz: ## RoboViz (3D ビューア) を起動
	$(ROBOVIZ_BIN) --serverPort=3200

demo-agent: ## SimSpark 同梱の最小デモエージェント (rcssagent3d) を起動
	$(COMPOSE) --profile demo run --rm demo-agent

agent: ## .NET 11 エージェントを起動
	$(DOTNET) run --project $(AGENT_PROJ) -- $(AGENT_ARGS)

agent-build: ## .NET 11 エージェントをビルド
	$(DOTNET) build $(AGENT_SLN)

agent-test: ## .NET 11 エージェントのテストを実行
	cd src/agents && $(DOTNET) test

tools-test: ## Python ツール (src/tools) の単体テストを実行
	uv run --project $(TOOLS_PROJ) --group cmaes --group rl pytest $(TOOLS_PROJ)

monitor-smoke: ## モニターポート 3200 の疎通確認（要サーバー起動、SMOKE_ARGS で引数指定）
	uv run --project $(TOOLS_PROJ) python $(TOOLS_PROJ)/monitor/monitor_smoke.py $(SMOKE_ARGS)

cmaes: ## CMA-ES でパラメータ最適化（要 make agent-build とサーバー起動、CMAES_ARGS で引数指定。例: CMAES_ARGS="--task walk"）
	$(AGENT_ENV) uv run --project $(TOOLS_PROJ) --group cmaes python $(TOOLS_PROJ)/cmaes/run_cmaes.py $(CMAES_ARGS)

cmaes-reeval: ## CMA-ES の候補を固定して再評価・比較（CMAES_ARGS で引数指定。例: CMAES_ARGS="--task walk --candidate default --candidate presets/cmaes/walk_type0.json --episodes 10"）
	$(AGENT_ENV) uv run --project $(TOOLS_PROJ) --group cmaes python $(TOOLS_PROJ)/cmaes/reeval_cmaes.py $(CMAES_ARGS)

tactics-cmaes: ## FatProxy 戦術係数を CMA-ES で最適化（要 make agent-build とサーバー起動、TACTICS_ARGS で引数指定。例: TACTICS_ARGS="--opponent-mode selfplay --swap-sides"）
	$(AGENT_ENV) uv run --project $(TOOLS_PROJ) --group cmaes python $(TOOLS_PROJ)/tactics/run_tactics.py optimize $(TACTICS_ARGS)

tactics-compare: ## 2 つの戦術パラメータ JSON を対戦させて比較（例: TACTICS_ARGS="--left-params runs/tactics/best_params.json --matches 4"）
	$(AGENT_ENV) uv run --project $(TOOLS_PROJ) --group cmaes python $(TOOLS_PROJ)/tactics/run_tactics.py compare $(TACTICS_ARGS)

benchmark: ## 自動ベンチマーク・A/B 試合評価を実行（要 make agent-build とサーバー起動、BENCH_ARGS で引数指定。例: BENCH_ARGS="--matches 5 --players 11"）
	$(AGENT_ENV) uv run --project $(TOOLS_PROJ) python $(TOOLS_PROJ)/benchmark/run_benchmark.py $(BENCH_ARGS)

rl-train: ## PPO（左右対称性拡張）で歩行方策を学習（要サーバー、RL_ARGS で引数指定。例: RL_ARGS="--total-timesteps 200000 --export-onnx"）
	uv run --project $(TOOLS_PROJ) --group rl python $(TOOLS_PROJ)/rl/train_ppo.py $(RL_ARGS)

rl-export: ## 学習済み PPO を ONNX へ書き出し（RL_ARGS で引数指定。例: RL_ARGS="--model runs/rl/ppo/model.zip --out walk.onnx"）
	uv run --project $(TOOLS_PROJ) --group rl python $(TOOLS_PROJ)/rl/export_onnx.py $(RL_ARGS)

rl-eval: ## 学習済み方策（.onnx / .zip）を実サーバーで評価（要サーバー、RL_ARGS で引数指定。例: RL_ARGS="--policy runs/rl/ppo/walk_policy.onnx --episodes 5 --command 1 0 0"）
	uv run --project $(TOOLS_PROJ) --group rl python $(TOOLS_PROJ)/rl/eval_policy.py $(RL_ARGS)

rl-fixtures: ## .NET テスト用の極小 ONNX フィクスチャを再生成
	uv run --project $(TOOLS_PROJ) --group rl python -W ignore $(TOOLS_PROJ)/rl/export_onnx.py --fresh --seed 0 --net-arch 16 --action-scale 60 --out $(ONNX_FIXTURES)/walk_policy_tiny.onnx
	uv run --project $(TOOLS_PROJ) --group rl python -W ignore $(TOOLS_PROJ)/rl/export_onnx.py --constant 0.5 --out $(ONNX_FIXTURES)/walk_policy_const.onnx
	uv run --project $(TOOLS_PROJ) --group rl python -W ignore $(TOOLS_PROJ)/rl/export_onnx.py --constant nan --out $(ONNX_FIXTURES)/walk_policy_nan.onnx
	uv run --project $(TOOLS_PROJ) --group rl python -W ignore $(TOOLS_PROJ)/rl/export_onnx.py --constant 0 --act-dim 3 --out $(ONNX_FIXTURES)/walk_policy_bad_shape.onnx
	uv run --project $(TOOLS_PROJ) --group rl python -W ignore $(TOOLS_PROJ)/rl/export_onnx.py --constant 0 --base-mode ik_walk --out $(ONNX_FIXTURES)/walk_policy_residual_zero.onnx

team: agent-build ## 1 チーム分（既定 11 体）の .NET 11 エージェントを起動
	$(LAUNCH_TEAM) --team "$(TEAM)" --players "$(PLAYERS)" $(AGENT_ARGS)

match-11v11: agent-build ## 11vs11（計 22 体）の .NET 11 エージェントを一括起動
	$(LAUNCH_TEAM) --team "$(TEAM)" --opponent "$(OPPONENT)" --players "$(PLAYERS)" $(AGENT_ARGS)
