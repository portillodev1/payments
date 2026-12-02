#!/usr/bin/env bash
# Sensores computacionais do repositório (eval gates).
# Uso: scripts/verify.sh [quick|full|infra]
#   quick: build sem warnings + formatação + todos os testes que não usam Docker
#   full:  quick + testes de integração (Testcontainers, exige Docker)
#   infra: lint e checagens de infraestrutura via imagens Docker com tag fixa (Dockerfiles e imagens)
# Sai com 0 só se tudo passar. A primeira falha interrompe e diz o que fazer.
set -euo pipefail
cd "$(dirname "$0")/.."

mode="${1:-quick}"
if [[ "$mode" != "quick" && "$mode" != "full" && "$mode" != "infra" ]]; then
  echo "uso: scripts/verify.sh [quick|full|infra]" >&2
  exit 2
fi

step() { printf '\n==> %s\n' "$1"; }
fail() { printf '\nFAIL [%s] %s\n' "$1" "$2" >&2; exit 1; }
require_docker() {
  docker info >/dev/null 2>&1 \
    || fail docker "Docker não está rodando (inicie com 'colima start'). Os testes de integração usam Testcontainers."
}

if [[ "$mode" == "infra" ]]; then
  HADOLINT_IMAGE=hadolint/hadolint:v2.15.1
  MAX_IMAGE_BYTES=$((250 * 1000 * 1000))   # IMG-03: 250 MB descomprimida
  images=("gateway-host:src/Gateway.Host/Dockerfile" "acquirer-simulator:src/Acquirer.Simulator/Dockerfile")
  smoke_containers=(verify-smoke-simulator verify-smoke-host)
  body_file="$(mktemp)"
  cleanup() { docker rm -f "${smoke_containers[@]}" >/dev/null 2>&1 || true; rm -f "$body_file"; }
  trap cleanup EXIT

  # Espera até 60 s por uma resposta HTTP com o status esperado; devolve o corpo em $body.
  wait_http() {
    local expected="$1"; shift
    local code=""
    for _ in $(seq 1 60); do
      code="$(curl -s -o "$body_file" -w '%{http_code}' "$@" || true)"
      [[ "$code" == "$expected" ]] && { body="$(cat "$body_file")"; return 0; }
      sleep 1
    done
    echo "último status: ${code:-sem resposta}" >&2
    return 1
  }

  require_docker

  for entry in "${images[@]}"; do
    dockerfile="${entry#*:}"
    step "hadolint $dockerfile"
    docker run --rm -i "$HADOLINT_IMAGE" < "$dockerfile" \
      || fail infra:hadolint "corrija os avisos do hadolint em $dockerfile."
  done

  for entry in "${images[@]}"; do
    name="${entry%%:*}"; dockerfile="${entry#*:}"
    step "docker build $name"
    docker build -q -f "$dockerfile" -t "$name:verify" . >/dev/null \
      || fail infra:build "a imagem $name não construiu; rode 'docker build -f $dockerfile .' e veja o erro."

    step "usuário não-root $name"
    user="$(docker image inspect --format '{{.Config.User}}' "$name:verify")"
    user="${user%%:*}"
    [[ -n "$user" && "$user" != "root" && "$user" != "0" ]] \
      || fail infra:user "a imagem $name roda como '${user:-<vazio>}'; o estágio final precisa de 'USER 1654' (usuário app da imagem base, IMG-02)."

    step "tamanho $name"
    size="$(docker image inspect --format '{{.Size}}' "$name:verify")"
    (( size <= MAX_IMAGE_BYTES )) \
      || fail infra:size "a imagem $name tem $((size / 1000000)) MB (limite 250 MB); confira se o runtime é aspnet chiseled (IMG-03)."
  done

  step "smoke acquirer-simulator (POST /authorizations tok_approved)"
  docker run -d --name verify-smoke-simulator -p 127.0.0.1::8080 acquirer-simulator:verify >/dev/null
  port="$(docker port verify-smoke-simulator 8080/tcp | head -n1 | sed 's/.*://')"
  wait_http 200 -X POST "http://127.0.0.1:$port/authorizations" -H 'Content-Type: application/json' \
    -d '{"paymentId":"6f1c2a52-6a3e-4c55-9d7a-0a4c1f0e9b11","amountInCents":1000,"cardToken":"tok_approved"}' \
    && [[ "$body" == *'"status":"approved"'* ]] \
    || { docker logs verify-smoke-simulator 2>&1 | tail -n 20 >&2
         fail infra:smoke-simulator "o simulador não aprovou tok_approved com 200 na porta 8080 (IMG-05)."; }

  step "smoke gateway-host (GET /health com Postgres, Kafka e Redis do compose)"
  if docker compose version >/dev/null 2>&1; then compose=(docker compose); else compose=(docker-compose); fi
  "${compose[@]}" up -d --wait postgres kafka redis >/dev/null \
    && "${compose[@]}" up kafka-init --exit-code-from kafka-init >/dev/null \
    || fail infra:smoke-host "a infra do compose não subiu; rode 'scripts/infra-up.sh' e veja o erro."
  docker run -d --name verify-smoke-host --network gateway_default -p 127.0.0.1::8080 \
    -e ConnectionStrings__Gateway='Host=postgres;Port=5432;Database=gateway;Username=gateway;Password=gateway' \
    -e Kafka__BootstrapServers=kafka:29092 \
    -e Redis__ConnectionString=redis:6379 \
    -e Acquirer__BaseUrl=http://verify-smoke-simulator:8080 \
    -e Database__MigrateOnStartup=true \
    -e Modules__Enabled__0=Payments \
    -e Modules__Enabled__1=Processing \
    gateway-host:verify >/dev/null
  port="$(docker port verify-smoke-host 8080/tcp | head -n1 | sed 's/.*://')"
  wait_http 200 "http://127.0.0.1:$port/health" \
    || { docker logs verify-smoke-host 2>&1 | tail -n 20 >&2
         fail infra:smoke-host "o Host não respondeu 200 em GET /health na porta 8080 (IMG-04); veja o log acima."; }

  printf '\nPASS verify %s\n' "$mode"
  exit 0
fi

step "build (TreatWarningsAsErrors)"
dotnet build Gateway.slnx -nologo -v quiet -clp:ErrorsOnly \
  || fail build "corrija os erros/warnings acima; warnings quebram o build."

step "format"
dotnet format Gateway.slnx --verify-no-changes --no-restore \
  || fail format "rode 'dotnet format Gateway.slnx' e confira o diff."

for p in tests/*/; do
  p="${p%/}"
  [[ "$(basename "$p")" == "IntegrationTests" ]] && continue
  step "test $(basename "$p")"
  dotnet test "$p" --no-build -nologo -v quiet \
    || fail "test:$(basename "$p")" "um teste falhou; corrija o código, não o teste (rules/testing.md)."
done

if [[ "$mode" == "full" ]]; then
  require_docker
  step "test IntegrationTests"
  dotnet test tests/IntegrationTests --no-build -nologo -v quiet \
    || fail test:IntegrationTests "um teste de integração falhou; veja a saída acima."
fi

printf '\nPASS verify %s\n' "$mode"
