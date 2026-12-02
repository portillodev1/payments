#!/usr/bin/env bash
# Reconstrói o contexto de uma sessão nova em poucas linhas, sem reler o repositório.
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1

echo "## Git"
echo "branch: $(git branch --show-current)"
git log --oneline -5
changes=$(git status --porcelain)
[[ -n "$changes" ]] && { echo "alterações não commitadas:"; echo "$changes"; } || echo "working tree limpo"

echo
echo "## Handoff (.specs/STATE.md)"
if [[ -f .specs/STATE.md ]]; then
  sed -n '/^## Handoff/,/^## /p' .specs/STATE.md | sed '$d'
else
  echo "(sem STATE.md)"
fi

echo
echo "## Tasks pendentes"
found=0
for t in .specs/features/*/tasks.md; do
  [[ -f "$t" ]] || continue
  found=1
  pending=$(grep -E '^### T[0-9]+:' "$t" | grep -v '✅' || true)
  echo "$t"
  [[ -n "$pending" ]] && echo "$pending" || echo "  todas concluídas"
done
[[ $found -eq 0 ]] && echo "(nenhuma feature com tasks.md)"

echo
echo "## Infra"
if docker info >/dev/null 2>&1; then
  docker ps --format '{{.Names}}\t{{.Status}}' | grep -E 'gateway' || echo "Docker ok, containers do gateway parados (scripts/infra-up.sh)"
else
  echo "Docker parado (colima start)"
fi
