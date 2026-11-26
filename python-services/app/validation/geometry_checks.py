"""Deterministic spatial checks for M3 plan geometry.

These checks establish room, wall and opening topology only.  They do not
claim parcel containment, requirements applicability or regulatory approval.
"""

from collections import defaultdict

from app.geometry.footprint.contracts import Diagnostic
from app.plan_editor.operations.engine import EPSILON, EditOperationError, validate_candidate_structure
from app.plan_editor.schemas.geometry import PlanGeometry


def _diagnostic(code: str, message: str, path: str | None = None, entity_id=None) -> Diagnostic:
    return Diagnostic(
        code=code,
        severity="CRITICAL",
        message=message,
        path=path,
        relatedEntityIds=[] if entity_id is None else [entity_id],
        sourceReferenceIds=[],
    )


def validate_plan_geometry(plan: PlanGeometry) -> list[Diagnostic]:
    """Return stable, sanitized diagnostics without mutating ``plan``."""

    try:
        validate_candidate_structure(plan)
    except EditOperationError as error:
        return [_diagnostic(error.code, "The candidate geometry failed structural validation.", entity_id=error.entity_id)]

    try:
        from shapely.geometry import LineString, Polygon
        from shapely.errors import ShapelyError
        from shapely.ops import unary_union
    except ImportError:
        return [_diagnostic("GEOMETRY_DEPENDENCY_UNAVAILABLE", "The geometry validator is unavailable.")]

    diagnostics: list[Diagnostic] = []
    try:
        for floor_index, floor in enumerate(plan.floors):
            room_shapes = []
            walls = {wall.id: wall for wall in floor.walls}
            for room_index, room in enumerate(floor.rooms):
                shape = Polygon([(point.x, point.y) for point in room.polygon])
                path = f"/floors/{floor_index}/rooms/{room_index}/polygon"
                if not shape.is_valid or shape.is_empty or shape.area <= EPSILON:
                    diagnostics.append(_diagnostic(
                        "ROOM_POLYGON_INVALID", "A room polygon is invalid or has no usable area.", path, room.id
                    ))
                    continue
                room_shapes.append((room, shape, room_index))
                buffered_boundary = shape.boundary.buffer(EPSILON)
                segments = []
                if len(room.wallIds) != len(set(room.wallIds)):
                    diagnostics.append(_diagnostic(
                        "ROOM_WALL_TOPOLOGY_INVALID",
                        "A room cannot reference the same wall more than once.",
                        f"/floors/{floor_index}/rooms/{room_index}/wallIds",
                        room.id,
                    ))
                for wall_id in room.wallIds:
                    wall = walls[wall_id]
                    segment = LineString(((wall.start.x, wall.start.y), (wall.end.x, wall.end.y)))
                    segments.append(segment)
                    if not buffered_boundary.covers(segment):
                        diagnostics.append(_diagnostic(
                            "ROOM_WALL_TOPOLOGY_INVALID",
                            "A referenced wall is not on the room boundary.",
                            f"/floors/{floor_index}/rooms/{room_index}/wallIds",
                            wall_id,
                        ))
                covered = unary_union(segments).buffer(EPSILON)
                if shape.boundary.difference(covered).length > EPSILON:
                    diagnostics.append(_diagnostic(
                        "ROOM_WALL_COVERAGE_INCOMPLETE",
                        "Referenced walls do not cover the complete room boundary.",
                        f"/floors/{floor_index}/rooms/{room_index}/wallIds",
                        room.id,
                    ))

            for first in range(len(room_shapes)):
                first_room, first_shape, first_index = room_shapes[first]
                for second_room, second_shape, second_index in room_shapes[first + 1:]:
                    if first_shape.intersection(second_shape).area > EPSILON:
                        diagnostics.append(_diagnostic(
                            "ROOM_INTERIORS_OVERLAP",
                            "Room interiors overlap.",
                            f"/floors/{floor_index}/rooms/{second_index}/polygon",
                            second_room.id,
                        ))

            by_wall = defaultdict(list)
            for opening_index, opening in enumerate(floor.openings):
                by_wall[opening.wallId].append((opening.offset, opening.offset + opening.width, opening_index, opening.id))
            for intervals in by_wall.values():
                intervals.sort()
                for previous, current in zip(intervals, intervals[1:]):
                    if current[0] < previous[1] - EPSILON:
                        diagnostics.append(_diagnostic(
                            "OPENINGS_OVERLAP",
                            "Openings on the same host wall overlap.",
                            f"/floors/{floor_index}/openings/{current[2]}",
                            current[3],
                        ))
    except (ShapelyError, ArithmeticError, TypeError, ValueError, KeyError):
        return [_diagnostic("GEOMETRY_CHECK_INCONCLUSIVE", "The geometry check could not be completed safely.")]

    return diagnostics
