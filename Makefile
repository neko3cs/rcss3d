.PHONY: help server stop roboviz wave demo-agent

SERVER_NAME := rcssserver3d
SERVER_IMAGE := rcss3d/rcssserver3d:latest
ROBOVIZ_BIN := /Applications/RoboViz.app/Contents/MacOS/launcher

help: ## コマンド一覧を表示
	@grep -E '^[a-zA-Z_-]+:.*?## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-14s %s\n", $$1, $$2}'

server: ## rcssserver3d (Docker) を起動
	docker run --rm --name $(SERVER_NAME) --platform linux/amd64 \
		-p 3100:3100 \
		-p 3200:3200 \
		$(SERVER_IMAGE)

stop: ## rcssserver3d コンテナを停止・削除
	docker rm -f $(SERVER_NAME)

roboviz: ## RoboViz (/Applications/RoboViz.app) を起動
	$(ROBOVIZ_BIN) --serverPort=3200

wave: ## 簡易手振りデモエージェントを起動
	python3 src/agents/wave_agent.py

demo-agent: ## SimSpark 同梱の最小デモエージェント (rcssagent3d) を起動
	docker run --rm --platform linux/amd64 \
		--entrypoint rcssagent3d \
		$(SERVER_IMAGE) \
		--host=host.docker.internal
