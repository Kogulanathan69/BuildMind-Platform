"""V3 regulation core: approved rule model, publication gate and applicability resolver."""

from .applicability import ApplicabilityResult, CategoryResolution, ProjectContext, resolve_applicability
from .rules import ApprovedRule, RuleRefusal, authoritative_rules

__all__ = [
    "ApplicabilityResult",
    "ApprovedRule",
    "CategoryResolution",
    "ProjectContext",
    "RuleRefusal",
    "authoritative_rules",
    "resolve_applicability",
]
