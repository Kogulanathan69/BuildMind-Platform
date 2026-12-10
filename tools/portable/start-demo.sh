#!/usr/bin/env bash
# start.sh with the residential-v2 room catalogue (and its matching size policy), the set used for demonstrations.
# configure.sh rewrites the API settings on every start, so always start through this script to keep the catalogue.
# Other settings (BM_EMAIL_MODE, BM_GMAIL_ADDRESS, BM_STATE, ...) pass through unchanged.
set -Eeuo pipefail
export BM_REQUIREMENT_CATALOGUE="${BM_REQUIREMENT_CATALOGUE:-requirement-catalogue.residential-v2.json}"
exec bash "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/start.sh" "$@"
