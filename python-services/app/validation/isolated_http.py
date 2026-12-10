"""Private, unregistered M6 validation HTTP application.

The deployed Python composition root does not mount this app.  A caller must
provide a server-side candidate resolver and internal-service tokens.
"""

import asyncio
import hmac
from dataclasses import dataclass
from typing import Awaitable, Callable
from uuid import UUID

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse
from pydantic import BaseModel, ConfigDict, ValidationError

from app.validation.boundary import ContractJsonError, parse_contract_json
from app.validation.evidence_provider import (
    ResolvedCandidateSnapshot,
    ResolvedConfirmedLand,
    TrustedValidationDependencies,
    compute_validation_evidence,
)
from app.validation.geometry_hash import is_geometry_hash

AUTH_HEADER = "X-BuildMind-Internal-Token"
MAX_BODY_BYTES = 16_384


@dataclass(frozen=True)
class InternalAuth:
    tokens: tuple[bytes, ...]

    @staticmethod
    def from_tokens(tokens: list[str]) -> "InternalAuth":
        if not 1 <= len(tokens) <= 2 or any(
            not isinstance(token, str) or not 32 <= len(token) <= 256
            or any(not " " < character < "\x7f" for character in token)
            for token in tokens
        ):
            raise ValueError("Internal authentication requires one or two valid tokens.")
        return InternalAuth(tuple(token.encode("ascii") for token in tokens))

    def accepts(self, presented: str | None) -> bool:
        candidate = (presented or "").encode("utf-8", errors="replace")
        matched = False
        for token in self.tokens:
            matched |= hmac.compare_digest(candidate, token)
        return matched


class ValidatePlanRequest(BaseModel):
    # UUIDs have no native JSON scalar representation, so canonical UUID
    # strings must be decoded while undeclared properties remain forbidden.
    model_config = ConfigDict(extra="forbid")
    projectId: UUID
    planId: UUID
    candidateId: UUID
    geometryHash: str


class SnapshotUnavailable(Exception):
    pass


class SnapshotNotFound(Exception):
    pass


Resolver = Callable[[UUID, UUID, UUID], Awaitable[ResolvedCandidateSnapshot]]


def _problem(status: int, code: str) -> JSONResponse:
    return JSONResponse(status_code=status, content={"code": code})


def create_validation_app(
    resolver: Resolver | None, auth: InternalAuth, *, resolver_timeout_seconds: float = 5.0
) -> FastAPI:
    if not 0.01 <= resolver_timeout_seconds <= 30:
        raise ValueError("Resolver timeout must be between 0.01 and 30 seconds.")
    app = FastAPI(title="BuildMind isolated M6 validation", docs_url=None, redoc_url=None, openapi_url=None)

    @app.middleware("http")
    async def guard(request: Request, call_next):
        presented = request.headers.getlist(AUTH_HEADER)
        if len(presented) != 1 or not auth.accepts(presented[0]):
            return _problem(401, "UNAUTHENTICATED")
        length = request.headers.get("content-length")
        if length is not None:
            if not length.isascii() or not length.isdigit():
                return _problem(400, "CONTENT_LENGTH_INVALID")
            try:
                declared_length = int(length)
            except (ValueError, OverflowError):
                return _problem(400, "CONTENT_LENGTH_INVALID")
            if declared_length > MAX_BODY_BYTES:
                return _problem(413, "PAYLOAD_TOO_LARGE")
        return await call_next(request)

    @app.exception_handler(Exception)
    async def unexpected(_: Request, __: Exception):
        return _problem(500, "INTERNAL_ERROR")

    @app.post("/plans/validate")
    async def validate(http: Request):
        if http.headers.get("content-type", "").split(";", 1)[0].strip().lower() != "application/json":
            return _problem(415, "JSON_REQUIRED")
        payload = bytearray()
        async for chunk in http.stream():
            if len(payload) + len(chunk) > MAX_BODY_BYTES:
                return _problem(413, "PAYLOAD_TOO_LARGE")
            payload.extend(chunk)
        try:
            request = parse_contract_json(ValidatePlanRequest, payload)
        except (ContractJsonError, ValidationError):
            return _problem(422, "VALIDATION_FAILED")
        if resolver is None:
            return _problem(503, "VALIDATION_DEPENDENCY_UNAVAILABLE")
        if not is_geometry_hash(request.geometryHash):
            return _problem(422, "GEOMETRY_HASH_INVALID")
        try:
            async with asyncio.timeout(resolver_timeout_seconds):
                snapshot = await resolver(request.projectId, request.planId, request.candidateId)
        except TimeoutError:
            return _problem(504, "VALIDATION_DEPENDENCY_TIMEOUT")
        except SnapshotNotFound:
            return _problem(404, "CANDIDATE_NOT_FOUND")
        except SnapshotUnavailable:
            return _problem(503, "VALIDATION_DEPENDENCY_UNAVAILABLE")
        if not isinstance(snapshot, ResolvedCandidateSnapshot):
            return _problem(503, "INVALID_DEPENDENCY_RESPONSE")
        if (
            snapshot.project_id != request.projectId
            or snapshot.plan_id != request.planId
            or snapshot.candidate_id != request.candidateId
        ):
            return _problem(503, "INVALID_DEPENDENCY_RESPONSE")
        if snapshot.confirmed_land is None:
            return _problem(503, "CONFIRMED_LAND_UNAVAILABLE")
        if (
            not isinstance(snapshot.confirmed_land, ResolvedConfirmedLand)
            or not isinstance(snapshot.dependencies, TrustedValidationDependencies)
            or not isinstance(snapshot.geometry_json, str)
            or not is_geometry_hash(snapshot.geometry_hash)
            or not isinstance(snapshot.confirmed_land.geometry_bytes, bytes)
        ):
            return _problem(503, "INVALID_DEPENDENCY_RESPONSE")
        if snapshot.confirmed_land.confirmed is not True:
            return _problem(503, "CONFIRMED_LAND_UNAVAILABLE")
        if (
            snapshot.confirmed_land.project_id != snapshot.project_id
            or snapshot.confirmed_land.revision_id != snapshot.land_revision_id
            or snapshot.confirmed_land.coordinate_frame_id != snapshot.coordinate_frame_id
            or not is_geometry_hash(snapshot.confirmed_land.geometry_hash)
        ):
            return _problem(503, "INVALID_DEPENDENCY_RESPONSE")
        if not hmac.compare_digest(snapshot.geometry_hash, request.geometryHash):
            return _problem(409, "CANDIDATE_SNAPSHOT_STALE")
        evidence = compute_validation_evidence(snapshot)
        return evidence.model_dump(mode="json")

    return app
