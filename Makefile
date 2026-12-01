.PHONY: help server stop roboviz demo-agent agent agent-build agent-test team match-11v11

COMPOSE := docker compose -f src/server/compose.yaml
ROBOVIZ_BIN := /Applications/RoboViz.app/Contents/MacOS/launcher
AGENT_DOTNET_ROOT ?= /opt/homebrew/opt/dotnet/libexec
AGENT_DOTNET_BIN ?= /opt/homebrew/bin/dotnet
DOTNET := DOTNET_ROOT=$(AGENT_DOTNET_ROOT) $(AGENT_DOTNET_BIN)
AGENT_SLN := src/agents/Rcss3d.Agents.slnx
AGENT_PROJ := src/agents/Rcss3d.Agent
TEAM ?= FC-neko3cs
OPPONENT ?= Opponent
PLAYERS ?= 11

help: ## コマンド一覧を表示
	@grep -E '^[a-zA-Z0-9_-]+:.*?## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-14s %s\n", $$1, $$2}'

server: ## rcssserver3d (Docker Compose) を起動
	$(COMPOSE) up

stop: ## rcssserver3d (Docker Compose) を停止・削除
	$(COMPOSE) down

roboviz: ## RoboViz (/Applications/RoboViz.app) を起動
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
	DOTNET_ROOT=$(AGENT_DOTNET_ROOT) src/agents/launch-team.sh --team "$(TEAM)" --players "$(PLAYERS)" $(AGENT_ARGS)

match-11v11: agent-build ## 11vs11（計 22 体）の .NET 11 エージェントを一括起動
	DOTNET_ROOT=$(AGENT_DOTNET_ROOT) src/agents/launch-team.sh --team "$(TEAM)" --opponent "$(OPPONENT)" --players "$(PLAYERS)" $(AGENT_ARGS)
