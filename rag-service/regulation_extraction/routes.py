"""Internal FastAPI routes for controlled regulation rule extraction over loaded verified sources."""

from __future__ import annotations

from collections import OrderedDict
from typing import Annotated, Any, Callable

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse
from pydantic import BaseModel, ConfigDict, Field, StringConstraints

from app.strict_json import read_json_object
from app.workload import WorkLimiter
from .config import ExtractionConfig
from .document_loader import from_loaded_corpus_entry
from .extraction_pipeline import ExtractionPipeline
from .review_exporter import export_review_package

DocumentId = Annotated[str, StringConstraints(pattern=r"^[a-f0-9]{64}$")]
JobId = Annotated[str, StringConstraints(pattern=r"^ext-[a-f0-9]{16}$")]


class StartExtractionJobRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")

    documentId: DocumentId
    includeTables: bool = True
    maxCandidates: int = Field(default=500, ge=1, le=2000)


class ExtractionJobStore:
    """Bounded in-memory review package cache keyed by deterministic jobId."""

    def __init__(self, capacity: int = 128) -> None:
        self._capacity = capacity
        self._jobs: OrderedDict[str, dict[str, Any]] = OrderedDict()

    def put(self, job_id: str, package: dict[str, Any]) -> None:
        if job_id in self._jobs:
            self._jobs.move_to_end(job_id)
        self._jobs[job_id] = package
        while len(self._jobs) > self._capacity:
            self._jobs.popitem(last=False)

    def get(self, job_id: str) -> dict[str, Any] | None:
        return self._jobs.get(job_id)


def _problem(status: int, code: str) -> JSONResponse:
    return JSONResponse(status_code=status, content={"code": code})


class _CorpusUnavailableError(Exception):
    pass


class _DocumentNotFoundError(Exception):
    pass


def _resolve_verified_document(engine: Any, document_id: str):
    """Build VerifiedDocument exclusively from the server's already loaded, hash-verified engine state."""
    service = getattr(engine, "_service", None) or getattr(engine, "service", None)
    retriever = getattr(service, "retriever", None)
    assessor = getattr(service, "assessor", None)
    if retriever is None or assessor is None:
        return None
    record = assessor.records.get(document_id)
    meta = assessor.registry.get(document_id)
    if record is None or meta is None:
        return None
    is_synthetic = not bool(getattr(assessor, "source_hashes", None))
    entry = {
        "record": record,
        "record_sha256": (assessor.source_hashes or {}).get(document_id),
        "metadata": {
            "jurisdiction": meta.get("jurisdiction"),
            "authority": meta.get("authority"),
            "warnings": [],
            "step4_source": meta,
        },
    }
    return from_loaded_corpus_entry(entry, synthetic=is_synthetic)


def register_extraction_routes(
    app: FastAPI,
    get_engine: Callable[[], Any],
    limiter: WorkLimiter,
    store: ExtractionJobStore | None = None,
) -> ExtractionJobStore:
    """Register internal extraction endpoints under the existing internal auth & strict JSON middleware."""
    jobs = store or ExtractionJobStore()

    def _run_job(req: StartExtractionJobRequest) -> dict[str, Any]:
        engine = get_engine()
        if engine is None:
            raise _CorpusUnavailableError()
        document = _resolve_verified_document(engine, req.documentId)
        if document is None:
            raise _DocumentNotFoundError()
        config = ExtractionConfig(
            ai_provider="none",
            allow_external_ai=False,
            max_candidates_per_document=req.maxCandidates,
            synthetic_mode=document.synthetic,
        )
        package = ExtractionPipeline(config).extract_and_export(document)
        jobs.put(package["jobId"], package)
        return package

    @app.get("/internal/v1/regulations/documents")
    async def list_loaded_documents():
        engine = get_engine()
        if engine is None:
            return _problem(503, "CORPUS_UNAVAILABLE")
        service = getattr(engine, "_service", None) or getattr(engine, "service", None)
        assessor = getattr(service, "assessor", None)
        if assessor is None:
            return _problem(503, "CORPUS_UNAVAILABLE")
        is_synthetic = not bool(getattr(assessor, "source_hashes", None))
        docs = []
        for doc_id in sorted(assessor.records.keys()):
            resolved = _resolve_verified_document(engine, doc_id)
            if resolved is None:
                continue
            docs.append({
                "documentId": resolved.document_id,
                "documentName": resolved.document_name,
                "documentSha256": resolved.document_sha256,
                "jurisdiction": resolved.jurisdiction,
                "authority": resolved.authority,
                "synthetic": resolved.synthetic,
                "chunkCount": len(resolved.pages),
            })
        return {"synthetic": is_synthetic, "documents": docs}

    @app.post("/internal/v1/regulations/extraction/jobs")
    async def create_extraction_job(http: Request):
        request = StartExtractionJobRequest.model_validate(await read_json_object(http))
        try:
            package = await limiter.run(_run_job, request)
        except _CorpusUnavailableError:
            return _problem(503, "CORPUS_UNAVAILABLE")
        except _DocumentNotFoundError:
            return _problem(404, "DOCUMENT_NOT_FOUND")
        return JSONResponse(status_code=201, content=package)

    @app.get("/internal/v1/regulations/extraction/jobs/{job_id}")
    async def get_extraction_job(job_id: str):
        if not job_id.startswith("ext-") or len(job_id) != 20:
            return _problem(422, "VALIDATION_FAILED")
        package = jobs.get(job_id)
        if package is None:
            return _problem(404, "JOB_NOT_FOUND")
        return package

    return jobs
