#!/usr/bin/env bash
# Sensores computacionais do repositório (eval gates).
# Uso: scripts/verify.sh [quick|full|infra]
#   quick: build sem warnings + formatação + todos os testes que não usam Docker
#   full:  quick + testes de integração (Testcontainers, exige Docker)
#   infra: lint e checagens de infraestrutura via imagens Docker com tag fixa (Terraform, Dockerfiles, imagens, scripts e workflows)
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
  TERRAFORM_IMAGE=hashicorp/terraform:1.17.3
  TFLINT_IMAGE=ghcr.io/terraform-linters/tflint:v0.66.0
  SHELLCHECK_IMAGE=koalaman/shellcheck:v0.11.0
  ACTIONLINT_IMAGE=rhysd/actionlint:1.7.12
  TF_PLUGIN_CACHE="${XDG_CACHE_HOME:-$HOME/.cache}/gateway-terraform-plugins"
  MAX_IMAGE_BYTES=$((250 * 1000 * 1000))   # IMG-03: 250 MB descomprimida
  images=("gateway-host:src/Gateway.Host/Dockerfile" "acquirer-simulator:src/Acquirer.Simulator/Dockerfile")
  smoke_containers=(verify-smoke-simulator verify-smoke-host)
  body_file="$(mktemp)"
  tf_test_log="$(mktemp)"
  fake_bin="$(mktemp -d)"
  # shellcheck disable=SC2329  # chamada pelo trap
  cleanup() { docker rm -f "${smoke_containers[@]}" >/dev/null 2>&1 || true; rm -rf "$body_file" "$tf_test_log" "$fake_bin"; }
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

  # Terraform com o usuário do host (arquivos em .terraform/ continuam dele) e cache de providers entre execuções.
  terraform_in() {
    local dir="$1"; shift
    docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp \
      -v "$PWD:/repo" -v "$TF_PLUGIN_CACHE:/plugin-cache" -e TF_PLUGIN_CACHE_DIR=/plugin-cache \
      -w "/repo/$dir" "$TERRAFORM_IMAGE" "$@"
  }

  require_docker

  # Antes do primeiro docker run: se o Docker criar o diretório do bind mount, ele nasce do root e o init falha.
  mkdir -p "$TF_PLUGIN_CACHE"

  step "terraform fmt"
  terraform_in infra/terraform fmt -check -recursive \
    || fail infra:terraform-fmt "rode 'terraform fmt -recursive infra/terraform' (ou a imagem $TERRAFORM_IMAGE) e confira o diff."

  for root in infra/terraform/*/; do
    root="${root%/}"
    step "terraform init/validate/test $root"
    terraform_in "$root" init -backend=false -input=false >/dev/null \
      || fail infra:terraform-init "terraform init falhou em $root; confira providers e o .terraform.lock.hcl."
    terraform_in "$root" validate \
      || fail infra:terraform-validate "corrija os erros de validação em $root."
    terraform_in "$root" test | tee "$tf_test_log" \
      || fail infra:terraform-test "um 'terraform test' falhou em $root; corrija a configuração, não o teste."
    # "0 passed" é falso verde: o Docker não enxergou o repositório (mount) ou a raiz ficou sem testes.
    passed="$(grep -oE '[0-9]+ passed' "$tf_test_log" | tail -n1 | cut -d' ' -f1)"
    (( ${passed:-0} > 0 )) \
      || fail infra:terraform-test "nenhum teste rodou em $root (0 passed); confira se a VM do Docker enxerga $PWD e se $root/tests tem arquivos .tftest.hcl."

    step "tflint $root"
    docker run --rm -v "$PWD:/repo" -w "/repo/$root" "$TFLINT_IMAGE" --config=/repo/infra/terraform/.tflint.hcl \
      || fail infra:tflint "corrija os avisos do tflint em $root."
  done

  step "shellcheck scripts"
  docker run --rm -v "$PWD:/repo" -w /repo "$SHELLCHECK_IMAGE" scripts/*.sh scripts/hooks/* \
    || fail infra:shellcheck "corrija os avisos do shellcheck acima (cada código SCnnnn tem explicação em shellcheck.net/wiki)."

  step "actionlint .github/workflows"
  docker run --rm -v "$PWD:/repo" -w /repo "$ACTIONLINT_IMAGE" \
    || fail infra:actionlint "corrija os erros do actionlint acima em .github/workflows."

  # CD-02: login na AWS só por OIDC; nenhum workflow usa access key.
  step "workflows sem access key"
  if grep -rnE 'AWS_ACCESS_KEY_ID|AWS_SECRET_ACCESS_KEY' .github; then
    fail infra:access-key "remova a access key dos workflows acima; o deploy assume o papel gateway-deploy por OIDC (role-to-assume)."
  fi

  # CD-08: sem AWS_DEPLOY_ROLE_ARN o job deploy precisa ser pulado (não falhar).
  step "guarda do job deploy no ci.yml"
  deploy_if="$(awk '/^  deploy:/ { f = 1; next } f && /^  [^ ]/ { f = 0 } f && /^    if:/' .github/workflows/ci.yml)"
  [[ "$deploy_if" == *"vars.AWS_DEPLOY_ROLE_ARN != ''"* ]] \
    || fail infra:deploy-guard "o 'if:' do job deploy em .github/workflows/ci.yml precisa conter vars.AWS_DEPLOY_ROLE_ARN != '' (CD-08)."

  # OPS-05: subcomando inválido ou ausente → uso + exit 2, sem chamar aws nem terraform (stubs no PATH denunciam).
  step "aws-env.sh com subcomando inválido"
  for tool in aws terraform; do
    printf '#!/bin/sh\ntouch "%s/called"\nexit 1\n' "$fake_bin" > "$fake_bin/$tool"
    chmod +x "$fake_bin/$tool"
  done
  check_usage() {
    local output code=0
    output="$(PATH="$fake_bin:$PATH" scripts/aws-env.sh "$@" 2>&1)" || code=$?
    [[ "$code" == 2 && "$output" == *"uso: scripts/aws-env.sh up|down|status"* && ! -e "$fake_bin/called" ]] \
      || fail infra:aws-env-usage "'scripts/aws-env.sh $*' saiu com $code; deveria imprimir o uso e sair com 2 antes de chamar aws/terraform (OPS-05)."
  }
  check_usage foo
  check_usage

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
  { "${compose[@]}" up -d --wait postgres kafka redis >/dev/null \
    && "${compose[@]}" up kafka-init --exit-code-from kafka-init >/dev/null; } \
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
