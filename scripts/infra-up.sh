#!/usr/bin/env bash
# Sobe Postgres, Redis, Kafka, a criação dos tópicos e a Kafka UI, e espera ficarem saudáveis.
set -euo pipefail
cd "$(dirname "$0")/.."

if docker compose version >/dev/null 2>&1; then compose=(docker compose); else compose=(docker-compose); fi

"${compose[@]}" up -d --wait postgres redis kafka kafka-ui
"${compose[@]}" up kafka-init --exit-code-from kafka-init
echo "Infra pronta: Postgres localhost:5433 · Redis localhost:6379 · Kafka localhost:9092 · Kafka UI http://localhost:8080"
