#!/usr/bin/env bash
# Shared connection-string env for local integration runs.
# Mirrors pr-validation.yml exactly — if these drift, the local reproduction
# stops predicting CI.
export CONNECTIONSTRINGS__DEFAULTCONNECTION="Host=127.0.0.1;Port=5432;Database=netcommerce;Username=postgres;Password=Password123!"
export CONNECTIONSTRINGS__REDIS="127.0.0.1:6379"
export Stripe__SecretKey="sk_test_mock"
export Stripe__WebhookSecret="whsec_test_secret"
export Stripe__AllowTestModeInProduction="true"