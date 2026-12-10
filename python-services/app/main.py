"""BuildMind private Python services.

`/health` is the unauthenticated liveness probe. Every `/internal/*` route requires the internal shared-secret token
(app/internal/auth.py; fail closed). Interactive docs and the OpenAPI document are disabled. Error bodies carry fixed
codes only: never exception text, request values, paths or tokens.
"""
import json
import logging

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse
from starlette.concurrency import run_in_threadpool
from pydantic import Field, RootModel, ValidationError

from typing import Annotated, Union
from app.internal.auth import AUTH_HEADER, REQUIRED_WITHOUT_TOKENS, InternalAuth
from app.internal.generation import ExtendedGenerationRunRequest, GenerationRunRequest, run_generation
from app.internal.generation_v3 import (
    EnvelopeEvaluationRequestV3,
    GeometryUpgradeRequestV3,
    RegulationValidationRequestV3,
    GenerationRunRequestV3,
    evaluate_envelope_request,
    run_generation_v3,
    upgrade_geometry_request,
    validate_regulation_request,
)
from app.plans.generation.routes import router as plans_generation_router
from app.internal.land import DependencyUnavailable as LandDependencyUnavailable
from app.internal.land import LandFeasibilityRequest, LandValidationRequest, assess_land_feasibility, validate_land
from app.internal.plan_validation import DependencyUnavailable as PlanDependencyUnavailable
from app.internal.plan_edit import parse_request as parse_edit_preview
from app.internal.plan_edit import preview as edit_preview
from app.internal.plan_validation import PlanValidationRequest, validate_plan
from app.internal.exact_plan_validation import ExactPlanValidationRequest, GeometryBindingError, validate_exact_plan
from app.internal.land_frame import LandFrameRequest, frame_from_request
from app.geometry.land.validation import LandGeometryError
from app.geometry.land.contracts import LandGeometryValidationRequest
from app.geometry.land.routes import validate_land_geometry
from app.internal.survey_extract import IntegrityRejected, SurveyExtractRequest
from app.internal.survey_extract import extract as extract_survey
from app.internal.survey_location import SurveyLocationRequest
from app.internal.survey_page import IntegrityRejected as PageRejected
from app.internal.survey_page import SurveyPageRequest
from app.internal.survey_page import render as render_survey_page
from app.internal.survey_location import compare as compare_survey_location
from app.plans.d06.d05_comparison_bridge import D05ComparisonBridgeError, compare_candidates_payload
from app.validation.boundary import ContractJsonError, parse_contract_json
from app.validation.boundary import _unique_members as _unique_json_members

MAX_BODY_BYTES = 2 * 1024 * 1024
# Survey extraction carries a base64 file of at most 6 MiB (about 8 MiB encoded): a larger limit for that route only.
SURVEY_EXTRACT_PATH = "/internal/v1/survey/extract"
SURVEY_MAX_BODY_BYTES = 9 * 1024 * 1024


# Exact geometry is limited to 1 MiB of UTF-8.
# Outer JSON escaping can expand it by up to six times.
# Reserve an additional 2 MiB for request metadata.
EXACT_PLAN_VALIDATE_PATH = "/internal/v2/plans/validate"
EXACT_PLAN_MAX_BODY_BYTES = 8 * 1024 * 1024


GenerationRunEnvelope = RootModel[
    Annotated[
        Union[GenerationRunRequest, ExtendedGenerationRunRequest, GenerationRunRequestV3],
        Field(discriminator="schemaVersion"),
    ]
]


DOCUMENT_INSPECT_PATH = "/internal/v3/regulations/documents/inspect"


def _limit(path: str) -> int:
    if path == SURVEY_EXTRACT_PATH:
        return SURVEY_MAX_BODY_BYTES
    if path == DOCUMENT_INSPECT_PATH:
        from app.regulations.v3.documents import MAX_UPLOAD_BYTES

        return MAX_UPLOAD_BYTES
    if path == EXACT_PLAN_VALIDATE_PATH:
        return EXACT_PLAN_MAX_BODY_BYTES
    return MAX_BODY_BYTES


def _json_preflight(raw: bytes) -> None:
    """Reject duplicate members and non-finite constants before model validation (same rules as M6 ingress)."""
    def _bad_constant(_token):
        raise ContractJsonError("Invalid JSON number.")

    try:
        json.loads(raw, object_pairs_hook=_unique_json_members, parse_constant=_bad_constant)
    except ContractJsonError:
        raise
    except (ValueError, RecursionError):
        raise ContractJsonError("Invalid contract JSON.") from None
logger = logging.getLogger("buildmind-python")


def _problem(status: int, code: str) -> JSONResponse:
    return JSONResponse(status_code=status, content={"code": code})


def create_app(auth: InternalAuth = REQUIRED_WITHOUT_TOKENS) -> FastAPI:
    application = FastAPI(title="BuildMind Python Services", version="0.2.0",
                          docs_url=None, redoc_url=None, openapi_url=None)

    @application.middleware("http")
    async def guard(request: Request, call_next):
        if request.url.path != "/health":
            presented = request.headers.getlist(AUTH_HEADER)
            failure = "UNAUTHENTICATED" if len(presented) > 1 else auth.check(presented[0] if presented else None)
            if failure == "AUTH_NOT_CONFIGURED":
                return _problem(503, failure)
            if failure is not None:
                return _problem(401, failure)
        length = request.headers.get("content-length")
        if length is not None and (not length.isdigit() or int(length) > _limit(request.url.path)):
            return _problem(413, "PAYLOAD_TOO_LARGE")
        return await call_next(request)

    async def raw_json(request: Request, media: str = "application/json") -> bytes:
        limit = _limit(request.url.path)
        buffer = bytearray()

        async for chunk in request.stream():
            if len(chunk) > limit - len(buffer):
                raise _Rejected(413, "PAYLOAD_TOO_LARGE")
            buffer.extend(chunk)

        raw = bytes(buffer)
        if request.headers.get("content-type", "").split(";")[0].strip().lower() != media:
            raise _Rejected(415, "UNSUPPORTED_MEDIA_TYPE")
        return raw

    async def body(request: Request, model):
        raw = await raw_json(request)
        try:
            return parse_contract_json(model, raw)
        except (ContractJsonError, ValidationError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.exception_handler(_Rejected)
    async def rejected(_: Request, exc: _Rejected) -> JSONResponse:
        return _problem(exc.status, exc.code)

    async def dependency_unavailable(_: Request, __: Exception) -> JSONResponse:
        return _problem(503, "DEPENDENCY_UNAVAILABLE")

    for dependency_error in (LandDependencyUnavailable, PlanDependencyUnavailable, ImportError):
        application.add_exception_handler(dependency_error, dependency_unavailable)

    @application.exception_handler(Exception)
    async def unexpected(_: Request, exc: Exception) -> JSONResponse:
        logger.error("Unhandled %s in python-services", type(exc).__name__)
        return _problem(500, "INTERNAL_ERROR")

    @application.get("/health")
    def health() -> dict[str, str]:
        return {"service": "buildmind-python", "status": "ok"}

    @application.post("/geometry/land/validate")
    async def m2_land_validate(request: Request):
        parsed = await body(request, LandGeometryValidationRequest)
        return await run_in_threadpool(validate_land_geometry, parsed)

    @application.post("/internal/v1/land/validate")
    async def land_validate(request: Request):
        return validate_land(await body(request, LandValidationRequest))

    @application.post("/internal/v1/land/feasibility")
    async def land_feasibility(request: Request):
        return assess_land_feasibility(await body(request, LandFeasibilityRequest))

    @application.post("/internal/v1/land/frame")
    async def land_frame(request: Request):
        parsed = await body(request, LandFrameRequest)
        try:
            return {"valid": True, "code": "VALID", **await run_in_threadpool(frame_from_request, parsed)}
        except LandGeometryError as error:
            # Invalid geometry or CRS is a validation result (like land/validate), not a dependency failure.
            return {"schemaVersion": "captain-land-frame/1", "valid": False, "code": str(error.args[0]) if error.args else "LAND_FRAME_INVALID"}

    @application.post("/internal/v1/generation/run")
    async def generation_run(request: Request):
        run = (await body(request, GenerationRunEnvelope)).root
        if isinstance(run, GenerationRunRequestV3):
            return await run_in_threadpool(run_generation_v3, run)
        return run_generation(run)

    @application.post("/internal/v3/envelope/evaluate")
    async def envelope_evaluate(request: Request):
        return await run_in_threadpool(evaluate_envelope_request, await body(request, EnvelopeEvaluationRequestV3))

    @application.post("/internal/v3/regulations/validate")
    async def regulation_validate(request: Request):
        try:
            return await run_in_threadpool(validate_regulation_request, await body(request, RegulationValidationRequestV3))
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.post("/internal/v3/regulations/assistant")
    async def regulation_assistant(request: Request):
        """Classified regulation evidence for one plan revision (WP03). Synthetic corpus only while 8B is on hold.

        Returns structured rules, source passages, unreviewed candidates, design assumptions and missing
        evidence, each labelled; it never generates prose and never decides an outcome.
        """
        from app.regulations.v3.assistant import (
            CorpusRetrieval,
            answer,
            build_context,
            enforce_deterministic_authority,
        )

        raw = await raw_json(request)
        try:
            doc = json.loads(raw)
            question = str(doc["question"])
            context = build_context(
                project_id=str(doc["projectId"]), land_revision_id=str(doc["landRevisionId"]),
                jurisdiction_id=doc.get("jurisdictionId"), plan_revision=doc.get("planRevision"),
                geometry_hash=doc.get("geometryIntegrityHash"), approved_rules=doc.get("approvedRules") or [],
                rule_checks=doc.get("ruleChecks") or [], documents=doc.get("documents") or [],
                candidates=doc.get("unreviewedCandidates") or [], assumptions=doc.get("designAssumptions") or [])
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None
        pack = answer(question, context, CorpusRetrieval(doc.get("documents") or []))
        return enforce_deterministic_authority(pack, context["ruleChecks"])

    @application.post("/internal/v3/regulations/documents/inspect")
    async def inspect_document(request: Request):
        """Validate an uploaded regulatory PDF and return the record to store (WP02).

        The body is the raw PDF with its declared metadata in the X-BuildMind-Document header (JSON). Nothing is
        written here: the caller owns storage, this service owns validation, page extraction and duplicates.
        """
        from app.regulations.v3.documents import DocumentError, DocumentMetadataV3, register_document

        content = await raw_json(request, media="application/pdf")
        declared = request.headers.get("x-buildmind-document") or ""
        try:
            metadata = DocumentMetadataV3.model_validate_json(declared)
        except ValueError:
            raise _Rejected(422, "DOCUMENT_METADATA_INVALID") from None
        try:
            return register_document(content, metadata)
        except DocumentError as error:
            raise _Rejected(422, str(error)) from None

    @application.get("/internal/v3/gis/capabilities")
    async def gis_capabilities(request: Request):
        from app.gis.providers import capabilities

        return capabilities(request.query_params.get("provider"))

    @application.post("/internal/v3/gis/measure")
    async def gis_measure(request: Request):
        from app.gis.measure import measure_ring, provider_change_is_safe

        raw = await raw_json(request)
        try:
            body = json.loads(raw)
            exterior = [(float(p["lng"]), float(p["lat"])) for p in body["exterior"]]
            source_crs = str(body.get("sourceCrs") or "EPSG:4326")
            calculation_crs = str(body["calculationCrs"])
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None
        from app.geometry.land.validation import LandGeometryError

        try:
            measured = measure_ring(exterior, source_crs, calculation_crs)
            measured["providerIndependence"] = provider_change_is_safe(exterior, source_crs, calculation_crs)
        except LandGeometryError as error:
            raise _Rejected(422, str(error)) from None
        return measured

    @application.post("/internal/v3/rules/check")
    async def rule_check(request: Request):
        from app.regulations.v3.rules import check_rule_payload

        raw = await raw_json(request)
        try:
            payload = json.loads(raw)
        except ValueError:
            raise _Rejected(422, "VALIDATION_FAILED") from None
        return check_rule_payload(payload)

    @application.post("/internal/v3/geometry/upgrade")
    async def geometry_upgrade(request: Request):
        try:
            return await run_in_threadpool(upgrade_geometry_request, await body(request, GeometryUpgradeRequestV3))
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.post("/internal/v3/drawings/render")
    async def drawings_render(request: Request):
        from app.internal.drawings_v3 import DrawingsRenderRequestV3, render_drawings_request

        try:
            return await run_in_threadpool(render_drawings_request, await body(request, DrawingsRenderRequestV3))
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.post("/internal/v3/requirements/check")
    async def requirements_check_v3(request: Request):
        from app.architecture.requirements_v3 import RequirementsCheckRequestV3, check_requirements_request

        try:
            return check_requirements_request(await body(request, RequirementsCheckRequestV3))
        except (KeyError, TypeError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.post("/internal/v3/plans/edit")
    async def plan_edit_v3(request: Request):
        from app.editing.v3 import EditRequestV3, edit

        return await run_in_threadpool(edit, await body(request, EditRequestV3))

    @application.post("/internal/v3/plans/refine")
    async def plan_refine_v3(request: Request):
        from app.editing.refinement import RefinementRequestV3, refine

        return await run_in_threadpool(refine, await body(request, RefinementRequestV3))

    @application.post("/internal/v1/plans/validate")
    async def plan_validate(request: Request):
        return validate_plan(await body(request, PlanValidationRequest))

    @application.post(EXACT_PLAN_VALIDATE_PATH)
    async def exact_plan_validate(request: Request):
        parsed = await body(request, ExactPlanValidationRequest)
        try:
            return await run_in_threadpool(validate_exact_plan, parsed)
        except GeometryBindingError:
            raise _Rejected(422, "VALIDATION_FAILED") from None

    @application.post(SURVEY_EXTRACT_PATH)
    async def survey_extract_handler(request: Request):
        parsed = await body(request, SurveyExtractRequest)
        try:
            # PDF parsing and OCR block: run in the threadpool, bounded by the subprocess timeouts in ocr.py.
            return await run_in_threadpool(extract_survey, parsed)
        except IntegrityRejected as error:
            raise _Rejected(422, str(error)) from None

    @application.post("/internal/v1/survey/page-image")
    async def survey_page_image(request: Request):
        parsed = await body(request, SurveyPageRequest)
        try:
            return await run_in_threadpool(render_survey_page, parsed)
        except PageRejected as error:
            raise _Rejected(422, str(error)) from None

    @application.post("/internal/v1/survey/location-check")
    async def survey_location_check(request: Request):
        return compare_survey_location(await body(request, SurveyLocationRequest))

    @application.post("/internal/v1/plans/edit-preview")
    async def plan_edit_preview(request: Request):
        raw = await raw_json(request)
        try:
            _json_preflight(raw)
            parsed = parse_edit_preview(raw)
        except (ContractJsonError, ValidationError, ValueError):
            raise _Rejected(422, "VALIDATION_FAILED") from None
        return edit_preview(parsed)

    @application.post("/internal/v1/plans/compare")
    async def plans_compare(request: Request):
        raw = await raw_json(request)
        try:
            _json_preflight(raw)
            doc = json.loads(raw)
            if not isinstance(doc, dict):
                raise ValueError("Expected JSON object.")
            return compare_candidates_payload(
                job_id=str(doc["jobId"]),
                project_id=str(doc["projectId"]),
                land_revision_id=str(doc["landRevisionId"]),
                requirements_revision_id=str(doc["requirementsRevisionId"]),
                alternatives=list(doc["alternatives"]),
            )
        except (ContractJsonError, ValidationError, KeyError, TypeError, ValueError, D05ComparisonBridgeError):
            raise _Rejected(422, "VALIDATION_FAILED") from None

    application.include_router(plans_generation_router)

    return application


class _Rejected(Exception):
    def __init__(self, status: int, code: str):
        super().__init__(code)
        self.status = status
        self.code = code


app = create_app(InternalAuth.from_environment())
