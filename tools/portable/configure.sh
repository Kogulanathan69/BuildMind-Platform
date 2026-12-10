#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

STATE="${BM_STATE:-${HOME}/.local/share/buildmind-v3-int}"
SECRETS="${STATE}/secrets"

runtime_password="$(cat "$SECRETS/mysql_runtime_password")"
migrator_password="$(cat "$SECRETS/mysql_migrator_password")"
jwt_key="$(cat "$SECRETS/jwt_signing_key")"
email_otp_key="$(cat "$SECRETS/email_otp_hmac_key")"
python_token="$(cat "$SECRETS/python_internal_token")"
rag_token="$(cat "$SECRETS/rag_internal_token")"

EMAIL_MODE="${BM_EMAIL_MODE:-mailpit}"
requirement_catalogue="${BM_REQUIREMENT_CATALOGUE:-requirement-catalogue.synthetic.json}"

case "$requirement_catalogue" in
    requirement-catalogue.synthetic.json|requirement-catalogue.residential-v2.json)
        ;;
    *)
        echo "UNSUPPORTED_REQUIREMENT_CATALOGUE" >&2
        exit 1
        ;;
esac

# The room-size policy that pairs with the catalogue: the residential catalogue offers rooms (dining, garage, ...) that
# only the extended policy gives an area for. Both files are synthetic development data, labelled as such.
generation_policy="generation-policy.synthetic.json"
if [[ "$requirement_catalogue" == "requirement-catalogue.residential-v2.json" ]]; then
    generation_policy="generation-policy.residential-v2.json"
fi

# Password reset mail links to the application's /auth pages. Local mail capture defaults to the dev server;
# an external mail mode sends only the code unless BM_PUBLIC_BASE_URL is given.
public_base_url="${BM_PUBLIC_BASE_URL:-}"
if [[ -z "$public_base_url" && "$EMAIL_MODE" == "mailpit" ]]; then
    public_base_url="http://localhost:4310/auth"
fi

case "$EMAIL_MODE" in
    mailpit)
        smtp_host="mailpit"
        smtp_port="1025"
        smtp_user="buildmind"
        smtp_from="no-reply@buildmind.invalid"
        otp_credentials="Authentication__EmailOtp__Smtp__Password=mailpit-local"
        captain_credentials=""
        allowed_recipient=""
        pause_outbox="false"
        recipient_mode="Restricted"
        ;;
    gmail)
        smtp_host="smtp.gmail.com"
        smtp_port="587"
        smtp_user="${BM_GMAIL_ADDRESS:-}"

        if [[ ! "$smtp_user" =~ ^[A-Za-z0-9._%+-]+@gmail\.com$ ]]; then
            echo "Valid BM_GMAIL_ADDRESS required" >&2
            exit 1
        fi

        if [[ ! -f "$SECRETS/gmail_app_password" || -L "$SECRETS/gmail_app_password" || ! -s "$SECRETS/gmail_app_password" ]]; then
            echo "Protected Gmail credential file required" >&2
            exit 1
        fi

        smtp_from="$smtp_user"
        allowed_recipient="$smtp_user"
        pause_outbox="true"
        # BM_RECIPIENT_MODE=customer lets the verification and reset mail reach any valid customer address through the
        # same Gmail sender. The default keeps delivery restricted to the sender address (safe development testing).
        case "${BM_RECIPIENT_MODE:-restricted}" in
            restricted) recipient_mode="Restricted" ;;
            customer) recipient_mode="Customer" ;;
            *) echo "BM_RECIPIENT_MODE must be restricted or customer" >&2; exit 1 ;;
        esac
        otp_credentials="Authentication__EmailOtp__Smtp__PasswordFile=/run/bm/secrets/gmail_app_password"
        captain_credentials="CaptainIntegration__Email__UserName=${smtp_user}"$'\n'"CaptainIntegration__Email__PasswordFile=/run/bm/secrets/gmail_app_password"
        ;;
    *)
        echo "Unsupported email mode" >&2
        exit 1
        ;;
esac

# AI provider: the real OpenAI-compatible provider is the intended runtime whenever an API key file has been provisioned
# (BM_AI_PROVIDER overrides). Without a key the deterministic, clearly-labelled local fallback is used.
ai_provider="${BM_AI_PROVIDER:-}"
if [[ -z "$ai_provider" ]]; then
    if [[ -s "$SECRETS/openai_api_key" ]]; then ai_provider="openai-compatible"; else ai_provider="rule-based-local"; fi
fi
case "$ai_provider" in openai-compatible|rule-based-local) ;; *) echo "UNSUPPORTED_AI_PROVIDER" >&2; exit 1 ;; esac

cat > "$SECRETS/api.env" <<EOF
ASPNETCORE_ENVIRONMENT=Development
ASPNETCORE_URLS=http://0.0.0.0:8080
Database__Enabled=true
ConnectionStrings__BuildMind=Server=mysql;Port=3306;Database=buildmind_dev;User ID=bm_runtime;Password=${runtime_password};SslMode=VerifyFull;SslCa=/run/bm/mysql/ca.pem;SslCert=/run/bm/mysql/client-cert.pem;SslKey=/run/bm/mysql/client-key.pem
Authentication__Enabled=true
Authentication__RefreshTokens__Enabled=true
Authentication__PasswordRecovery__Enabled=true
Authentication__EmailOtp__Enabled=true
Authentication__EmailOtp__HmacKey=${email_otp_key}
Authentication__EmailOtp__Smtp__Host=${smtp_host}
Authentication__EmailOtp__Smtp__Port=${smtp_port}
Authentication__EmailOtp__Smtp__Username=${smtp_user}
${otp_credentials}
Authentication__EmailOtp__Smtp__FromAddress=${smtp_from}
Authentication__EmailOtp__Smtp__RecipientMode=${recipient_mode}
Authentication__EmailOtp__Smtp__AllowedRecipient=$([[ "$recipient_mode" == "Customer" ]] && echo "" || echo "$allowed_recipient")
Jwt__Issuer=buildmind-portable
Jwt__Audience=buildmind-portable-api
Jwt__SigningKey=${jwt_key}
Cors__AllowedOrigins__0=http://localhost:4310
Cors__AllowedOrigins__1=http://127.0.0.1:4310
Cors__AllowedOrigins__2=http://localhost:4300
Cors__AllowedOrigins__3=http://127.0.0.1:4300
CaptainIntegration__Enabled=true
CaptainIntegration__RequirementCatalogueFile=/app/samples/${requirement_catalogue}
CaptainIntegration__GenerationPolicyFile=/app/samples/${generation_policy}
CaptainIntegration__ArchitectRecipientsFile=/app/samples/architect-directory.synthetic.json
CaptainIntegration__SurveyStorageDirectory=/var/lib/buildmind/surveys
CaptainIntegration__ReportStorageDirectory=/var/lib/buildmind/reports
CaptainIntegration__SharingPolicyVersion=captain-sharing-policy-dev-1
CaptainIntegration__SurveyWorker__PollSeconds=2
CaptainIntegration__SurveyWorker__LeaseSeconds=120
CaptainIntegration__AiEdit__Provider=${ai_provider}
CaptainIntegration__AiEdit__BaseUrl=https://api.openai.com
CaptainIntegration__AiEdit__Model=gpt-4.1-mini
CaptainIntegration__AiEdit__ApiKeyFile=/run/bm/secrets/openai_api_key
CaptainIntegration__AiEdit__TimeoutSeconds=90
CaptainIntegration__Assistant__Enabled=${BM_ASSISTANT_LLM:-true}
CaptainIntegration__Voice__Enabled=${BM_ASSISTANT_VOICE:-true}
CaptainIntegration__Email__SmtpHost=${smtp_host}
CaptainIntegration__Email__SmtpPort=${smtp_port}
CaptainIntegration__Email__FromAddress=${smtp_from}
CaptainIntegration__Email__PublicBaseUrl=${public_base_url}
CaptainIntegration__Email__AllowedRecipient=${allowed_recipient}
CaptainIntegration__Email__PauseOutbox=${pause_outbox}
${captain_credentials}
CaptainIntegration__Email__UseStartTls=true
CaptainIntegration__Email__AllowExternalDelivery=true
CaptainIntegration__PythonMtls__ServerCaFile=/run/bm/pki/server-ca.crt
CaptainIntegration__PythonMtls__ClientCertFile=/run/bm/pki/api-client.crt
CaptainIntegration__PythonMtls__ClientKeyFile=/run/bm/pki/api-client.key
Services__Python__Enabled=true
Services__Python__BaseUrl=https://python-services:8091
Services__Python__AuthToken=${python_token}
Services__Python__TimeoutSeconds=60
Services__Rag__Enabled=true
Services__Rag__BaseUrl=https://rag-service:8092
Services__Rag__AuthToken=${rag_token}
Regulations__Retrieval__Enabled=true
BuildMind__V3__GenerationEngine=v3
BuildMind__V3__JurisdictionId=SYNTH-AUTHORITY-1
BuildMind__V3__Artifacts__StorageRoot=/var/lib/buildmind/artifacts
SSL_CERT_FILE=/run/bm/ca-bundle.pem
EOF

cat > "$SECRETS/migrator.env" <<EOF
BUILDMIND_MIGRATIONS_CONNECTION=Server=mysql;Port=3306;Database=buildmind_dev;User ID=bm_migrator;Password=${migrator_password};SslMode=VerifyFull;SslCa=/run/bm/mysql/ca.pem;SslCert=/run/bm/mysql/client-cert.pem;SslKey=/run/bm/mysql/client-key.pem
EOF

cat > "$SECRETS/rag.env" <<EOF
BUILDMIND_RAG_AUTH=required
BUILDMIND_RAG_INTERNAL_TOKENS=${rag_token}
EOF

mkdir -p "$STATE/corpus"
chmod 700 "$STATE/corpus"

chmod 600 "$SECRETS/api.env"
chmod 600 "$SECRETS/migrator.env"
chmod 600 "$SECRETS/rag.env"

echo "PORTABLE_API_CONFIGURATION_READY"
echo "PORTABLE_MIGRATION_CONFIGURATION_READY"
echo "PORTABLE_RAG_CONFIGURATION_READY"
echo "PORTABLE_SERVICE_CONFIGURATION_READY"
