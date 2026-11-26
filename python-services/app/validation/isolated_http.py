"""Explicitly composed, token-gated local HTTP app for M6 validation."""

from hmac import compare_digest

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse
from pydantic import ValidationError
from starlette.concurrency import run_in_threadpool
from starlette.requests import ClientDisconnect

from .boundary import ContractJsonError, format_public_validation_errors, parse_contract_json
from .evidence_provider import (
    EvidenceRejected, ProviderUnavailable, SnapshotSource, ValidationRequest,
    ValidationResponse, validate_snapshot,
)

ROUTE = "/plans/validate"
TOKEN_HEADER = "X-BuildMind-Internal-Token"
MAX_REQUEST_BYTES = 64 * 1024


def _error(status: int, code: str, diagnostics=None) -> JSONResponse:
    return JSONResponse({"code": code, "diagnostics": diagnostics or []}, status_code=status)


def create_validation_app(internal_token: str, resolve: SnapshotSource) -> FastAPI:
    """Caller must bind service to an approved local interface and supply scoped snapshots."""
    if len(internal_token) < 32 or not internal_token.isascii() or not internal_token.isalnum():
        raise ValueError("Configure a local alphanumeric internal token of at least 32 characters.")
    token = internal_token.encode("ascii")
    app = FastAPI(title="BuildMind M6 Isolated Geometry Validation", version="0.1.0")

    @app.get("/health")
    def health() -> dict[str, str]:
        return {"service": "buildmind-m6-validation-isolated", "status": "ok"}

    @app.post(
        ROUTE,
        response_model=ValidationResponse,
        responses={status: {"description": description} for status, description in {
            400: "Invalid or duplicate JSON", 401: "Internal authentication required",
            404: "Candidate absent from authorized scope", 409: "Stale or mismatched binding",
            413: "Request exceeds isolated size limit", 415: "JSON content type required",
            422: "Unsupported or invalid schema", 503: "Trusted evidence source unavailable",
        }.items()},
        openapi_extra={
            "security": [{"InternalToken": []}],
            "requestBody": {"required": True, "content": {"application/json": {
                "schema": ValidationRequest.model_json_schema()
            }}},
        },
    )
    async def validate(request: Request):
        supplied = request.headers.getlist(TOKEN_HEADER)
        if len(supplied) != 1 or not compare_digest(supplied[0].encode("latin-1"), token):
            return _error(401, "INTERNAL_AUTH_REQUIRED")
        if request.headers.get("content-type", "").partition(";")[0].strip().lower() != "application/json":
            return _error(415, "JSON_CONTENT_TYPE_REQUIRED")
        body = bytearray()
        try:
            async for chunk in request.stream():
                if len(body) + len(chunk) > MAX_REQUEST_BYTES:
                    return _error(413, "REQUEST_TOO_LARGE")
                body.extend(chunk)
        except ClientDisconnect:
            return _error(400, "REQUEST_INCOMPLETE")
        try:
            submitted = parse_contract_json(ValidationRequest, body)
        except ContractJsonError as error:
            return _error(400, "INVALID_JSON", format_public_validation_errors(error))
        except ValidationError as error:
            return _error(422, "REQUEST_SCHEMA_INVALID", format_public_validation_errors(error))
        try:
            return await run_in_threadpool(validate_snapshot, submitted, resolve)
        except EvidenceRejected as error:
            return _error(error.status, error.code)
        except (ProviderUnavailable, TimeoutError, ConnectionError):
            return _error(503, "VALIDATION_PROVIDER_UNAVAILABLE")

    original_openapi = app.openapi

    def openapi():
        schema = original_openapi()
        schema["components"]["securitySchemes"] = {
            "InternalToken": {"type": "apiKey", "in": "header", "name": TOKEN_HEADER},
        }
        return schema

    app.openapi = openapi
    return app
