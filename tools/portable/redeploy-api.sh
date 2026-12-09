#!/usr/bin/env bash
# Rebuild and replace only the API container, keeping private storage provisioning in the loop.
# `up --no-deps api` alone skips artifacts-init and can leave the survey/report/artifact directories missing
# (the API then reports storage unavailable on /health/ready and answers 503 on uploads). Honour BM_EMAIL_MODE and
# BM_REQUIREMENT_CATALOGUE exactly as start.sh does.
set -Eeuo pipefail
TOOLS="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
bash "$TOOLS/compose.sh" build api
bash "$TOOLS/compose.sh" up -d --no-build --no-deps artifacts-init
bash "$TOOLS/compose.sh" up -d --no-build --wait --wait-timeout 300 api
