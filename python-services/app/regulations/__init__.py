"""M6 regulatory constraint integration package (REG-01..REG-18 consumer & validator)."""

from .compliance_evaluator import ComplianceVerdict, evaluate_feasibility_constraints, evaluate_plan_compliance
from .contracts import (
    ApplicableRegulatoryConstraints,
    REGULATION_DIAGNOSTIC_MESSAGES,
)

__all__ = [
    "ApplicableRegulatoryConstraints",
    "ComplianceVerdict",
    "REGULATION_DIAGNOSTIC_MESSAGES",
    "evaluate_feasibility_constraints",
    "evaluate_plan_compliance",
]
