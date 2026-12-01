#!/usr/bin/env bash
# Sensores computacionais do repositório (eval gates).
# Uso: scripts/verify.sh [quick|full]
#   quick: build sem warnings + formatação + todos os testes que não usam Docker
#   full:  quick + testes de integração (Testcontainers, exige Docker)
# Sai com 0 só se tudo passar. A primeira falha interrompe e diz o que fazer.
set -euo pipefail
cd "$(dirname "$0")/.."

mode="${1:-quick}"
if [[ "$mode" != "quick" && "$mode" != "full" ]]; then
  echo "uso: scripts/verify.sh [quick|full]" >&2
  exit 2
fi

step() { printf '\n==> %s\n' "$1"; }
fail() { printf '\nFAIL [%s] %s\n' "$1" "$2" >&2; exit 1; }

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
  docker info >/dev/null 2>&1 \
    || fail docker "Docker não está rodando (inicie com 'colima start'). Os testes de integração usam Testcontainers."
  step "test IntegrationTests"
  dotnet test tests/IntegrationTests --no-build -nologo -v quiet \
    || fail test:IntegrationTests "um teste de integração falhou; veja a saída acima."
fi

printf '\nPASS verify %s\n' "$mode"
