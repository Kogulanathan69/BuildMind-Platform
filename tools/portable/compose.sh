#!/usr/bin/env bash
set -Eeuo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

export BM_STATE="${BM_STATE:-${HOME}/.local/share/buildmind-v3-int}"
export BM_UID="$(id -u)"
export BM_GID="$(id -g)"
export BM_API_PORT="${BM_API_PORT:-5382}"
export BM_MAIL_PORT="${BM_MAIL_PORT:-8227}"

command -v docker >/dev/null 2>&1 || {
    echo "DOCKER_CLI_UNAVAILABLE" >&2
    exit 1
}

docker compose version >&2

requirement_catalogue="${BM_REQUIREMENT_CATALOGUE:-requirement-catalogue.synthetic.json}"

case "$requirement_catalogue" in
    requirement-catalogue.synthetic.json|requirement-catalogue.residential-v2.json)
        ;;
    *)
        echo "UNSUPPORTED_REQUIREMENT_CATALOGUE" >&2
        exit 1
        ;;
esac

# The room-size policy that pairs with the catalogue (both files are synthetic development data, labelled as such).
generation_policy="generation-policy.synthetic.json"
if [[ "$requirement_catalogue" == "requirement-catalogue.residential-v2.json" ]]; then
    generation_policy="generation-policy.residential-v2.json"
fi

# The room-size policy that pairs with the catalogue (both files are synthetic development data, labelled as such).
generation_policy="generation-policy.synthetic.json"
if [[ "$requirement_catalogue" == "requirement-catalogue.residential-v2.json" ]]; then
    generation_policy="generation-policy.residential-v2.json"
fi

sample_file="$(find "$ROOT" -type f \
    -name "$requirement_catalogue" \
    -print -quit)"

if [[ -z "$sample_file" ]]; then
    echo "REQUIREMENT_SAMPLE_NOT_FOUND" >&2
    exit 1
fi

export BM_SAMPLES="$(dirname "$sample_file")"

for file in \
    "$requirement_catalogue" \
    "$generation_policy" \
    architect-directory.synthetic.json
do
    [[ -f "$BM_SAMPLES/$file" ]] || {
        echo "REQUIRED_SAMPLE_MISSING: $file" >&2
        exit 1
    }
    echo "SAMPLE_FOUND: $file" >&2
done

email_mode="${BM_EMAIL_MODE:-mailpit}"
api_env="$BM_STATE/secrets/api.env"

if [[ ! -f "$api_env" ]]; then
    echo "API_CONFIGURATION_REQUIRED" >&2
    exit 1
fi

case "$email_mode" in
    mailpit)
        expected_host="mailpit"
        ;;
    gmail)
        expected_host="smtp.gmail.com"
        ;;
    *)
        echo "UNSUPPORTED_EMAIL_MODE" >&2
        exit 1
        ;;
esac

if ! grep -Fxq "Authentication__EmailOtp__Smtp__Host=$expected_host" "$api_env" ||
   ! grep -Fxq "CaptainIntegration__Email__SmtpHost=$expected_host" "$api_env"; then
    echo "EMAIL_MODE_CONFIGURATION_MISMATCH" >&2
    exit 1
fi

if [[ "$email_mode" == "gmail" ]]; then
    if ! grep -Fxq "CaptainIntegration__Email__PauseOutbox=true" "$api_env"; then
        echo "GMAIL_OUTBOX_PAUSE_REQUIRED" >&2
        exit 1
    fi
fi

compose_files=(--file "$ROOT/deploy/portable/compose.yml")

case "${BM_EMAIL_MODE:-mailpit}" in
    mailpit)
        ;;
    gmail)
        credential="$BM_STATE/secrets/gmail_app_password"
        if [[ ! -f "$credential" || -L "$credential" || ! -s "$credential" ]]; then
            echo "GMAIL_CREDENTIAL_FILE_REQUIRED" >&2
            exit 1
        fi
        compose_files+=(--file "$ROOT/deploy/portable/compose.gmail.yml")
        ;;
    *)
        echo "UNSUPPORTED_EMAIL_MODE" >&2
        exit 1
        ;;
esac

docker compose \
    --project-name "${BM_PROJECT_NAME:-bm-v3-int}" \
    "${compose_files[@]}" \
    "$@"
