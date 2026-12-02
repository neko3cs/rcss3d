.PHONY: help server stop roboviz demo-agent agent agent-build agent-test team match-11v11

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
  LAUNCH_TEAM := powershell -NoProfile -ExecutionPolicy Bypass -File src/agents/launch-team.ps1
else
  DOCKER ?= docker
  ROBOVIZ_BIN ?= /Applications/RoboViz.app/Contents/MacOS/launcher
  AGENT_DOTNET_ROOT ?= /opt/homebrew/opt/dotnet/libexec
  AGENT_DOTNET_BIN ?= /opt/homebrew/bin/dotnet
  DOTNET := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) $(AGENT_DOTNET_BIN)
  LAUNCH_TEAM := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) src/agents/launch-team.sh
endif

COMPOSE := $(DOCKER) compose -f src/server/compose.yaml

help: ## コマンド一覧を表示
ifeq ($(OS),Windows_NT)
	@powershell -NoProfile -Command "Get-Content -Encoding UTF8 '$(firstword $(MAKEFILE_LIST))' | Select-String '^([a-zA-Z0-9_-]+):.*?## (.*)$$' | ForEach-Object { '  {0,-14} {1}' -f $$_.Matches[0].Groups[1].Value, $$_.Matches[0].Groups[2].Value }"
else
	@grep -E '^[a-zA-Z0-9_-]+:.*?## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-14s %s\n", $$1, $$2}'
endif

server: ## rcssserver3d (Docker Compose) を起動
	$(COMPOSE) up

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

team: agent-build ## 1 チーム分（既定 11 体）の .NET 11 エージェントを起動
	$(LAUNCH_TEAM) --team "$(TEAM)" --players "$(PLAYERS)" $(AGENT_ARGS)

match-11v11: agent-build ## 11vs11（計 22 体）の .NET 11 エージェントを一括起動
	$(LAUNCH_TEAM) --team "$(TEAM)" --opponent "$(OPPONENT)" --players "$(PLAYERS)" $(AGENT_ARGS)
