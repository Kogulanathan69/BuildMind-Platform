"""Internal M6 plan generation FastAPI router."""

from fastapi import APIRouter, Request
from fastapi.responses import JSONResponse
from pydantic import ValidationError

from app.internal.auth import AUTH_HEADER, TOKENS_VARIABLE, InternalAuth
from app.plans.generation.contracts import GenerationInput
from app.plans.generation.service import generate_plans
from app.validation.boundary import (
    ContractJsonError,
    format_public_validation_errors,
    parse_contract_json,
)

# Same canonical auth configuration as Captain /internal/* routes.
TOKENS_ENV_VAR = TOKENS_VARIABLE
MAX_BODY_BYTES = 1_048_576

router = APIRouter(prefix="/plans", tags=["Plans"])


def _problem(status: int, code: str, errors: list[dict[str, str]] | None = None) -> JSONResponse:
    content: dict[str, object] = {"code": code}
    if errors is not None:
        content["errors"] = errors
    return JSONResponse(status_code=status, content=content)


def _internal_auth_failure(request: Request) -> tuple[int, str] | None:
    """Re-check central per-service credentials at the router boundary.

    Both this D05 route and Captain's global middleware use the same secret
    configuration, including token-file rotation and development-only bypass.
    In production, absent or invalid configuration always fails closed.
    """
    try:
        auth = InternalAuth.from_environment()
    except (ValueError, RuntimeError):
        return 503, "AUTH_NOT_CONFIGURED"
    presented = request.headers.getlist(AUTH_HEADER)
    failure = (
        "UNAUTHENTICATED" if len(presented) > 1
        else auth.check(presented[0] if presented else None)
    )
    if failure is None:
        return None
    return (503 if failure == "AUTH_NOT_CONFIGURED" else 401), failure


@router.post("/generate")
async def generate(http: Request) -> JSONResponse:
    """Execute bounded 2D residential plan generation from a GenerationInput snapshot."""
    auth_failure = _internal_auth_failure(http)
    if auth_failure is not None:
        return _problem(*auth_failure)

    media_type = http.headers.get("content-type", "").split(";", 1)[0].strip().lower()
    if media_type != "application/json":
        return _problem(415, "JSON_REQUIRED")

    declared_length = http.headers.get("content-length")
    if declared_length is not None:
        if not declared_length.isascii() or not declared_length.isdigit():
            return _problem(400, "CONTENT_LENGTH_INVALID")
        if int(declared_length) > MAX_BODY_BYTES:
            return _problem(413, "PAYLOAD_TOO_LARGE")

    payload = bytearray()
    async for chunk in http.stream():
        if len(payload) + len(chunk) > MAX_BODY_BYTES:
            return _problem(413, "PAYLOAD_TOO_LARGE")
        payload.extend(chunk)

    try:
        request = parse_contract_json(GenerationInput, bytes(payload))
    except (ContractJsonError, ValidationError) as error:
        return _problem(422, "VALIDATION_FAILED", format_public_validation_errors(error))

    try:
        result = generate_plans(request)
    except Exception:
        return _problem(500, "INTERNAL_ERROR")

    return JSONResponse(status_code=200, content=result.model_dump(mode="json"))
