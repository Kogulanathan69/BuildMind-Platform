#!/usr/bin/env bash
# Registers and publishes the SYNTHETIC, development-only rule set through the admin review API (two-person approval:
# the registering admin cannot publish; a second admin does). Run from an interactive terminal; both administrators'
# credentials are typed at hidden prompts and passed to the container by environment only (never arguments, never
# printed, never written to disk). Needs two ACTIVE, email-verified admin accounts. Synthetic rules are not regulations;
# real rule publication stays on hold (STEP 8B / G06).
#   bash tools/v3/run-synthetic-rules.sh [api-base-url]     (default http://127.0.0.1:5382)
set -Eeuo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
BASE="${1:-http://127.0.0.1:5382}"
[[ -t 0 ]] || { echo "An interactive terminal is required (hidden password prompts)." >&2; exit 64; }
read -r  -p "Registering admin email: " BM_ADMIN_EMAIL
read -r -s -p "Registering admin password (hidden): " BM_ADMIN_PASSWORD; echo
read -r  -p "Second (publishing) admin email: " BM_ADMIN2_EMAIL
read -r -s -p "Second admin password (hidden): " BM_ADMIN2_PASSWORD; echo
[[ "${BM_ADMIN_EMAIL,,}" != "${BM_ADMIN2_EMAIL,,}" ]] || { echo "The two administrators must be different accounts." >&2; exit 65; }
export BM_ADMIN_EMAIL BM_ADMIN_PASSWORD BM_ADMIN2_EMAIL BM_ADMIN2_PASSWORD
docker run --rm --network host -e BM_ADMIN_EMAIL -e BM_ADMIN_PASSWORD -e BM_ADMIN2_EMAIL -e BM_ADMIN2_PASSWORD \
    -v "$ROOT:/w:ro" -w /w "buildmind-python:${BM_IMAGE_TAG:-v3-int}" python3 tools/v3/register_synthetic_rules.py "$BASE"
