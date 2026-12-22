#!/usr/bin/env bash
# Fails when a test or mock bypass flag is part of what we release: the manifests in
# infra/ or the release workflow itself. Comments may name the flags.
set -euo pipefail
cd "$(dirname "$0")/.."

pattern='AllowTestModeInProduction|AllowMockInProduction|AllowInMemoryInProduction'
hits=$(grep -RInE "$pattern" infra/ .github/workflows/release.yml | grep -vE '^[^:]+:[0-9]+:[[:space:]]*#' || true)

if [ -n "$hits" ]; then
  echo "$hits"
  echo "FAIL: test/mock bypass flags must never appear in release artifacts."
  exit 1
fi
echo "No bypass flags in the release path."
