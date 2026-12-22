#!/usr/bin/env bash
# Run EXACTLY what pr-validation.yml runs, with the env it now declares.
#
# This exists to prove the fix before it reaches CI. The three Payments tests that
# failed with "Missing connection string" should now pass against real
# Postgres and Redis — turning "I believe this works" into "this works".
set -uo pipefail
cd "$(dirname "$0")/.."

export CONNECTIONSTRINGS__DEFAULTCONNECTION="Host=127.0.0.1;Port=5432;Database=netcommerce;Username=postgres;Password=Password123!"
export CONNECTIONSTRINGS__REDIS="127.0.0.1:6379"
export Stripe__SecretKey="sk_test_mock"
export Stripe__WebhookSecret="whsec_test_secret"
export Stripe__AllowTestModeInProduction="true"

dotnet test --nologo -c Release \
  --filter "Category!=Integration&Category!=AutomatedLoadTest"