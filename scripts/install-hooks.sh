#!/usr/bin/env bash
# Aponta o git deste clone para os hooks versionados em scripts/hooks.
set -euo pipefail
cd "$(dirname "$0")/.."
git config core.hooksPath scripts/hooks
echo "hooks instalados (core.hooksPath=scripts/hooks)"
