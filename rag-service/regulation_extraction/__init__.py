"""Source-grounded Sri Lankan building regulation rule extraction package (M7 / STEP 8B prep).

AI-generated or deterministic candidate rules are ALWAYS produced as PENDING, unverified, and inactive.
Nothing in this package can approve, legally verify, or publish active regulatory constraints.
"""

from .config import ExtractionConfig
from .extraction_pipeline import ExtractionPipeline, extract_document_rules
from .schemas import (
    CategoryCode,
    CandidateRule,
    ConflictFlag,
    ExtractionJobResult,
    QuarantinedCandidate,
    RuleType,
)

__all__ = [
    "CategoryCode",
    "CandidateRule",
    "ConflictFlag",
    "ExtractionConfig",
    "ExtractionJobResult",
    "ExtractionPipeline",
    "QuarantinedCandidate",
    "RuleType",
    "extract_document_rules",
]
