#!/usr/bin/env bash
# Reproduce the Docker build's failing step locally, and verify the fix.
#
# src/Api/Dockerfile step 10/11 runs:
#     RUN dotnet run -- codegen write
# with no running services. HostApplicationBuilder.Build() validates the whole DI
# graph there, so a service that needs a missing connection string fails the
# image with exit 134 (SIGABRT). This runs the same command locally.
#
# Run from the repo root.
set -uo pipefail
cd "$(dirname "$0")/.."

API_DIR="src/Api"

echo "=== running: dotnet run --project src/Api -- codegen write ==="

# Without a database connection string the run fails earlier, on Wolverine's
# outbox check, and never reaches the DI validation. So supply one.
out=$(cd "$API_DIR" && \
  ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5432;Database=netcommerce;Username=postgres;Password=Password123!" \
  ASPNETCORE_ENVIRONMENT=Development \
  timeout 600 dotnet run --no-launch-profile -- codegen write 2>&1)
code=$?

echo "--- last 25 lines ---"
echo "$out" | tail -25

echo
if [ $code -eq 0 ]; then
  echo "PASS: codegen write succeeded (exit 0)"
else
  echo "FAIL: codegen write exited $code (Docker saw 134)"
  echo "$out" | grep -aiE 'AggregateException|not able to be constructed' | head -5
  exit 1
fi