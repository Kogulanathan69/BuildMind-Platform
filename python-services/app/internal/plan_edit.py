"""Captain edit-preview route over the existing M3 operations engine (no new edit rules).

The engine applies one structured edit command to the source geometry and checks referential integrity only. The
caller (C# API) then obtains server-issued validation evidence separately, so `validation` is always null here.
"""
import json
from typing import Literal
from uuid import UUID

from pydantic import BaseModel, ConfigDict

from app.architecture.normalize import has_shared_walls, normalize_geometry
from app.geometry.planning_frame import STORED_PLACES, plan_angle, turn_points
from app.plan_editor.operations.engine import EditOperationError, apply_command

_NORMALIZE_MESSAGES = {
    "ROOMS_OVERLAP": "The edited rooms would overlap.",
    "OPENING_NO_LONGER_FITS_WALL": "A door or window would no longer fit on its wall.",
    "OPENING_WALL_MISSING": "A door or window lost its wall.",
    "NORMALIZE_NON_RECTANGULAR_ROOM": "Only rectangular rooms can be edited in an architectural plan.",
    "CIRCULATION_ROOM_UNREACHABLE": "A room could no longer be reached through doors.",
    "BATHROOM_PASS_THROUGH": "A room could only be reached through a bathroom.",
    "CORRIDOR_TOO_NARROW": "The hallway would become too narrow.",
    "NO_ENTRANCE": "The plan would have no entrance.",
}
from app.plan_editor.schemas.commands import PlanEditCommand
from app.plan_editor.schemas.geometry import DRAFT_SCHEMA_VERSION, PlanGeometry
from app.plan_editor.schemas.results import EditDiagnostic, EditResult


class EditPreviewRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")

    schemaVersion: Literal["captain-plan-edit-preview/1"]
    baseRevisionId: UUID
    sourceGeometry: PlanGeometry
    command: PlanEditCommand


def parse_request(raw: bytes) -> EditPreviewRequest:
    # Strict JSON mode: no type coercion (numbers stay numbers, UUIDs must be canonical strings).
    return EditPreviewRequest.model_validate_json(raw, strict=True)


def preview(request: EditPreviewRequest) -> dict:
    """Preview one edit command. A plan that stands at an angle is edited square-on and turned back."""
    source = request.sourceGeometry.model_dump(mode="json")
    angle = plan_angle(source["floors"])
    if not angle:
        return _preview_square(request)
    square = PlanGeometry.model_validate(turn_points(source, -angle))
    result = _preview_square(request.model_copy(update={"sourceGeometry": square}))
    if result.get("candidateGeometry"):
        result["candidateGeometry"] = turn_points(result["candidateGeometry"], angle, STORED_PLACES)
    return result


def _preview_square(request: EditPreviewRequest) -> dict:
    command = request.command
    try:
        candidate, changed = apply_command(request.sourceGeometry, command)
    except EditOperationError as error:
        result = EditResult(
            schemaVersion=DRAFT_SCHEMA_VERSION, commandId=command.commandId, baseRevisionId=request.baseRevisionId,
            status="rejected",
            diagnostics=[EditDiagnostic(code=error.code, message=str(error), severity="error", entityId=error.entity_id)],
        )
        return json.loads(result.model_dump_json())
    # Architectural plans (shared canonical walls): rebuild walls, re-attach openings and re-check access.
    source = request.sourceGeometry.model_dump(mode="json")
    if any(has_shared_walls(f) for f in source["floors"]):
        normalized, problems = normalize_geometry(candidate.model_dump(mode="json"), {str(command.floorId)})
        if problems:
            result = EditResult(
                schemaVersion=DRAFT_SCHEMA_VERSION, commandId=command.commandId, baseRevisionId=request.baseRevisionId,
                status="rejected",
                diagnostics=[EditDiagnostic(code=code, message=_NORMALIZE_MESSAGES.get(code, "The edited plan is not valid."),
                                            severity="error") for code in problems],
            )
            return json.loads(result.model_dump_json())
        candidate = PlanGeometry.model_validate(normalized)
    result = EditResult(
        schemaVersion=DRAFT_SCHEMA_VERSION, commandId=command.commandId, baseRevisionId=request.baseRevisionId,
        status="accepted", candidateGeometry=candidate, changedEntityIds=changed,
    )
    return json.loads(result.model_dump_json())
