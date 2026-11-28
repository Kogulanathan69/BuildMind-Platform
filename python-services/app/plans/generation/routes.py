"""Internal M6 plan generation FastAPI router."""

import hmac
import os

from fastapi import APIRouter, Request
from fastapi.responses import JSONResponse
from pydantic import ValidationError

from app.plans.generation.contracts import GenerationInput
from app.plans.generation.service import generate_plans
from app.validation.boundary import (
    ContractJsonError,
    format_public_validation_errors,
    parse_contract_json,
)

AUTH_HEADER = "X-BuildMind-Internal-Token"
TOKENS_ENV_VAR = "BUILDMIND_PYTHON_INTERNAL_TOKENS"
MAX_BODY_BYTES = 1_048_576

router = APIRouter(prefix="/plans", tags=["Plans"])


def _problem(status: int, code: str, errors: list[dict[str, str]] | None = None) -> JSONResponse:
    content: dict[str, object] = {"code": code}
    if errors is not None:
        content["errors"] = errors
    return JSONResponse(status_code=status, content=content)


def _check_internal_token(request: Request) -> bool:
    configured = os.environ.get(TOKENS_ENV_VAR, "").strip()
    if not configured:
        # A missing server secret must never make an internal route public.
        return False
    tokens = [item.strip().encode("utf-8") for item in configured.split(",") if item.strip()]
    if not tokens:
        return False
    presented = request.headers.getlist(AUTH_HEADER)
    if len(presented) != 1:
        return False
    candidate = presented[0].encode("utf-8", errors="replace")
    matched = False
    for token in tokens:
        matched |= hmac.compare_digest(candidate, token)
    return matched


@router.post("/generate")
async def generate(http: Request) -> JSONResponse:
    """Execute bounded 2D residential plan generation from a GenerationInput snapshot."""
    if not _check_internal_token(http):
        return _problem(401, "UNAUTHENTICATED")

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
