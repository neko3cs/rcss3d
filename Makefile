.PHONY: help server stop roboviz wave demo-agent

COMPOSE := docker compose -f src/server/compose.yaml
ROBOVIZ_BIN := /Applications/RoboViz.app/Contents/MacOS/launcher

help: ## コマンド一覧を表示
	@grep -E '^[a-zA-Z_-]+:.*?## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-14s %s\n", $$1, $$2}'

server: ## rcssserver3d (Docker Compose) を起動
	$(COMPOSE) up

stop: ## rcssserver3d (Docker Compose) を停止・削除
	$(COMPOSE) down

roboviz: ## RoboViz (/Applications/RoboViz.app) を起動
	$(ROBOVIZ_BIN) --serverPort=3200

wave: ## 簡易手振りデモエージェントを起動
	python3 src/agents/wave_agent.py

demo-agent: ## SimSpark 同梱の最小デモエージェント (rcssagent3d) を起動
	$(COMPOSE) --profile demo run --rm demo-agent
