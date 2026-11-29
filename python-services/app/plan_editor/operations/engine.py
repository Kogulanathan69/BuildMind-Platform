"""Pure candidate transformations for the provisional M3 plan editor.

These checks protect referential integrity and obvious degeneracy. They are not
the M6 authoritative architectural, boundary, overlap, or regulatory validator.
"""

from __future__ import annotations

from math import hypot
from uuid import UUID

from pydantic import ValidationError

from ..schemas.commands import (
    AddOpeningPayload,
    AddRoomPayload,
    MoveOpeningPayload,
    MoveRoomPayload,
    PlanEditCommand,
    RemoveRoomPayload,
    ResizeRoomPayload,
    UpdateWallPayload,
)
from ..schemas.geometry import CoordinatePoint, Floor, PlanGeometry, Room, Wall

EPSILON = 1e-9


class EditOperationError(ValueError):
    def __init__(self, code: str, message: str, entity_id: UUID | None = None) -> None:
        super().__init__(message)
        self.code = code
        self.entity_id = entity_id


def _find_floor(plan: PlanGeometry, floor_id: UUID) -> Floor:
    floor = next((item for item in plan.floors if item.id == floor_id), None)
    if floor is None:
        raise EditOperationError("FLOOR_NOT_FOUND", "The requested floor does not exist.", floor_id)
    return floor


def _wall_length(wall: Wall) -> float:
    return hypot(wall.end.x - wall.start.x, wall.end.y - wall.start.y)


def _assert_unique_ids(plan: PlanGeometry) -> None:
    seen: set[UUID] = set()
    for floor in plan.floors:
        for entity in (*floor.rooms, *floor.walls, *floor.openings):
            if entity.id in seen:
                raise EditOperationError("DUPLICATE_ENTITY_ID", "Entity identifiers must be unique.", entity.id)
            seen.add(entity.id)


def _assert_floor_references(floor: Floor) -> None:
    wall_ids = {wall.id for wall in floor.walls}
    for room in floor.rooms:
        missing = next((wall_id for wall_id in room.wallIds if wall_id not in wall_ids), None)
        if missing is not None:
            raise EditOperationError(
                "INVALID_GEOMETRY_REFERENCE", "A room references a missing wall.", missing
            )
    for opening in floor.openings:
        wall = next((candidate for candidate in floor.walls if candidate.id == opening.wallId), None)
        if wall is None:
            raise EditOperationError(
                "INVALID_GEOMETRY_REFERENCE", "An opening references a missing wall.", opening.id
            )
        if opening.offset + opening.width > _wall_length(wall) + EPSILON:
            raise EditOperationError(
                "INVALID_OPENING_POSITION", "The opening does not fit on its parent wall.", opening.id
            )
    for wall in floor.walls:
        if _wall_length(wall) <= EPSILON:
            raise EditOperationError("INVALID_GEOMETRY_REFERENCE", "A wall cannot be degenerate.", wall.id)


def validate_candidate_structure(plan: PlanGeometry) -> None:
    """Run bounded structural checks without claiming authoritative validity."""

    _assert_unique_ids(plan)
    floor_ids: set[UUID] = set()
    for floor in plan.floors:
        if floor.id in floor_ids:
            raise EditOperationError("DUPLICATE_ENTITY_ID", "Floor identifiers must be unique.", floor.id)
        floor_ids.add(floor.id)
        _assert_floor_references(floor)


def _room_wall_usage(floor: Floor, room: Room) -> dict[UUID, int]:
    return {
        wall_id: sum(wall_id in candidate.wallIds for candidate in floor.rooms)
        for wall_id in room.wallIds
    }


def _translate_point(point: CoordinatePoint, delta_x: float, delta_y: float) -> CoordinatePoint:
    return CoordinatePoint(x=point.x + delta_x, y=point.y + delta_y)


def _replace_room(floor: Floor, room: Room) -> None:
    floor.rooms = [room if existing.id == room.id else existing for existing in floor.rooms]


MIN_ADJUSTED_ROOM_EXTENT_M = 0.5
_EDGE_TOLERANCE_M = 1e-6


def _room_rect(room: Room) -> tuple[float, float, float, float] | None:
    xs = [p.x for p in room.polygon]
    ys = [p.y for p in room.polygon]
    x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    if x1 - x0 <= EPSILON or y1 - y0 <= EPSILON:
        return None
    # Verify axis-aligned rectangular polygon vertices lie on the bounding box perimeter.
    for pt in room.polygon:
        on_x = abs(pt.x - x0) <= _EDGE_TOLERANCE_M or abs(pt.x - x1) <= _EDGE_TOLERANCE_M
        on_y = abs(pt.y - y0) <= _EDGE_TOLERANCE_M or abs(pt.y - y1) <= _EDGE_TOLERANCE_M
        if not (on_x and on_y):
            return None
    return (x0, y0, x1, y1)


def _rect_polygon(rect: tuple[float, float, float, float]) -> list[CoordinatePoint]:
    x0, y0, x1, y1 = rect
    return [
        CoordinatePoint(x=x0, y=y0),
        CoordinatePoint(x=x1, y=y0),
        CoordinatePoint(x=x1, y=y1),
        CoordinatePoint(x=x0, y=y1),
        CoordinatePoint(x=x0, y=y0),
    ]


def _geometric_touching_neighbors(
    floor: Floor,
    target_room: Room,
    old_rect: tuple[float, float, float, float],
    new_rect: tuple[float, float, float, float],
) -> list[Room]:
    ox0, oy0, ox1, oy1 = old_rect
    nx0, ny0, nx1, ny1 = new_rect
    moved_left = abs(nx0 - ox0) > _EDGE_TOLERANCE_M
    moved_right = abs(nx1 - ox1) > _EDGE_TOLERANCE_M
    moved_bottom = abs(ny0 - oy0) > _EDGE_TOLERANCE_M
    moved_top = abs(ny1 - oy1) > _EDGE_TOLERANCE_M
    neighbors: list[Room] = []
    for candidate in floor.rooms:
        if candidate.id == target_room.id:
            continue
        c_rect = _room_rect(candidate)
        if c_rect is None:
            continue
        ax0, ay0, ax1, ay1 = c_rect
        y_overlap = min(ay1, oy1) - max(ay0, oy0) > _EDGE_TOLERANCE_M
        x_overlap = min(ax1, ox1) - max(ax0, ox0) > _EDGE_TOLERANCE_M
        touches = (
            (moved_left and abs(ax1 - ox0) <= _EDGE_TOLERANCE_M and y_overlap)
            or (moved_right and abs(ax0 - ox1) <= _EDGE_TOLERANCE_M and y_overlap)
            or (moved_bottom and abs(ay1 - oy0) <= _EDGE_TOLERANCE_M and x_overlap)
            or (moved_top and abs(ay0 - oy1) <= _EDGE_TOLERANCE_M and x_overlap)
        )
        if touches:
            neighbors.append(candidate)
    return neighbors


def _apply_neighbor_adjustment(
    floor: Floor,
    target_room: Room,
    old_rect: tuple[float, float, float, float],
    new_rect: tuple[float, float, float, float],
    neighbors: list[Room],
) -> list[UUID]:
    nx0, ny0, nx1, ny1 = new_rect
    ox0, oy0, ox1, oy1 = old_rect
    if nx1 - nx0 < MIN_ADJUSTED_ROOM_EXTENT_M or ny1 - ny0 < MIN_ADJUSTED_ROOM_EXTENT_M:
        raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Adjusted room would be smaller than minimum extent.", target_room.id)

    adjusted_rects: dict[UUID, tuple[float, float, float, float]] = {target_room.id: new_rect}
    for neighbor in neighbors:
        n_rect = _room_rect(neighbor)
        if n_rect is None:
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Non-rectangular neighbor cannot be adjusted.", neighbor.id)
        ax0, ay0, ax1, ay1 = n_rect
        if (abs(ax0 - ox0) <= _EDGE_TOLERANCE_M and abs(ax1 - ox1) <= _EDGE_TOLERANCE_M
                and abs(ay0 - oy0) <= _EDGE_TOLERANCE_M and abs(ay1 - oy1) <= _EDGE_TOLERANCE_M):
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Coincident overlapping room cannot be separated automatically.", neighbor.id)

        adj_x0, adj_y0, adj_x1, adj_y1 = ax0, ay0, ax1, ay1
        if abs(ax1 - ox0) <= _EDGE_TOLERANCE_M and min(ay1, oy1) - max(ay0, oy0) > _EDGE_TOLERANCE_M:
            adj_x1 = nx0
        if abs(ax0 - ox1) <= _EDGE_TOLERANCE_M and min(ay1, oy1) - max(ay0, oy0) > _EDGE_TOLERANCE_M:
            adj_x0 = nx1
        if abs(ay1 - oy0) <= _EDGE_TOLERANCE_M and min(ax1, ox1) - max(ax0, ox0) > _EDGE_TOLERANCE_M:
            adj_y1 = ny0
        if abs(ay0 - oy1) <= _EDGE_TOLERANCE_M and min(ax1, ox1) - max(ax0, ox0) > _EDGE_TOLERANCE_M:
            adj_y0 = ny1

        if adj_x1 - adj_x0 < MIN_ADJUSTED_ROOM_EXTENT_M or adj_y1 - adj_y0 < MIN_ADJUSTED_ROOM_EXTENT_M:
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Adjacent neighbor room would shrink below minimum extent.", neighbor.id)
        adjusted_rects[neighbor.id] = (adj_x0, adj_y0, adj_x1, adj_y1)

    # Check non-overlap against all other rooms on floor.
    all_boxes: dict[UUID, tuple[float, float, float, float]] = {}
    for item in floor.rooms:
        box_rect = adjusted_rects.get(item.id) or _room_rect(item)
        if box_rect is not None:
            all_boxes[item.id] = box_rect
    ids = list(all_boxes)
    for i, a_id in enumerate(ids):
        ax0, ay0, ax1, ay1 = all_boxes[a_id]
        for b_id in ids[i + 1:]:
            if a_id not in adjusted_rects and b_id not in adjusted_rects:
                continue
            bx0, by0, bx1, by1 = all_boxes[b_id]
            inter_w = min(ax1, bx1) - max(ax0, bx0)
            inter_h = min(ay1, by1) - max(ay0, by0)
            if inter_w > _EDGE_TOLERANCE_M and inter_h > _EDGE_TOLERANCE_M:
                raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Neighbor adjustment causes room overlap.", target_room.id)

    old_boxes: dict[UUID, tuple[float, float, float, float]] = {target_room.id: old_rect}
    for n in neighbors:
        old_boxes[n.id] = _room_rect(n)  # already verified non-None

    # Map every edge endpoint belonging to affected rooms so walls track cleanly.
    point_transforms: list[tuple[tuple[float, float, float, float], tuple[float, float, float, float], set[UUID]]] = [
        (old_boxes[rid], adjusted_rects[rid], set(next(r.wallIds for r in floor.rooms if r.id == rid)))
        for rid in adjusted_rects
    ]

    changed: list[UUID] = []
    for rid, new_r in adjusted_rects.items():
        rm = next(item for item in floor.rooms if item.id == rid)
        _replace_room(floor, rm.model_copy(update={"polygon": _rect_polygon(new_r)}))
        changed.append(rid)

    affected_wall_ids = {wid for _, _, wids in point_transforms for wid in wids}
    for index, wall in enumerate(floor.walls):
        if wall.id not in affected_wall_ids:
            continue
        old_len = _wall_length(wall)
        # Prefer target's mapping for walls owned by target (including shared partition).
        ordered_transforms = sorted(point_transforms, key=lambda item: 0 if wall.id in set(target_room.wallIds) and item[0] == old_rect else 1)

        def _tx(pt: CoordinatePoint) -> CoordinatePoint:
            for ob, nb, wids in ordered_transforms:
                if wall.id not in wids:
                    continue
                ox_lo, oy_lo, ox_hi, oy_hi = ob
                nx_lo, ny_lo, nx_hi, ny_hi = nb
                if (abs(pt.x - ox_lo) <= _EDGE_TOLERANCE_M or abs(pt.x - ox_hi) <= _EDGE_TOLERANCE_M) and (
                    abs(pt.y - oy_lo) <= _EDGE_TOLERANCE_M or abs(pt.y - oy_hi) <= _EDGE_TOLERANCE_M
                ):
                    return CoordinatePoint(
                        x=nx_lo if abs(pt.x - ox_lo) <= _EDGE_TOLERANCE_M else nx_hi,
                        y=ny_lo if abs(pt.y - oy_lo) <= _EDGE_TOLERANCE_M else ny_hi,
                    )
            return pt

        updated_wall = wall.model_copy(update={"start": _tx(wall.start), "end": _tx(wall.end)})
        new_len = _wall_length(updated_wall)
        if new_len <= EPSILON:
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Adjusted wall collapsed to zero length.", wall.id)
        floor.walls[index] = updated_wall
        changed.append(wall.id)
        if old_len > EPSILON:
            ratio = new_len / old_len
            for oi, opening in enumerate(floor.openings):
                if opening.wallId == wall.id:
                    new_offset = opening.offset * ratio
                    if new_offset + opening.width > new_len + EPSILON:
                        raise EditOperationError("INVALID_OPENING_POSITION", "Adjusted wall cannot retain opening.", opening.id)
                    floor.openings[oi] = opening.model_copy(update={"offset": new_offset})
                    changed.append(opening.id)

    return changed


def _move_room(floor: Floor, target_id: UUID, payload: MoveRoomPayload) -> list[UUID]:
    room = next((item for item in floor.rooms if item.id == target_id), None)
    if room is None:
        raise EditOperationError("ROOM_NOT_FOUND", "The requested room does not exist.", target_id)
    usage = _room_wall_usage(floor, room)
    shared = {wid for wid, count in usage.items() if count > 1}
    if shared:
        if payload.neighborPolicy != "adjustAdjacent":
            raise EditOperationError(
                "UNSUPPORTED_TOPOLOGY", "Moving a room with shared walls requires an approved neighbor policy.", target_id
            )
        old_rect = _room_rect(room)
        if old_rect is None:
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Non-rectangular shared-wall move is unsupported.", target_id)
        new_rect = (old_rect[0] + payload.deltaX, old_rect[1] + payload.deltaY, old_rect[2] + payload.deltaX, old_rect[3] + payload.deltaY)
        neighbors = [r for r in floor.rooms if r.id != room.id and (set(r.wallIds) & shared)]
        return _apply_neighbor_adjustment(floor, room, old_rect, new_rect, neighbors)
    if payload.neighborPolicy == "adjustAdjacent":
        old_rect = _room_rect(room)
        if old_rect is not None:
            new_rect = (old_rect[0] + payload.deltaX, old_rect[1] + payload.deltaY, old_rect[2] + payload.deltaX, old_rect[3] + payload.deltaY)
            neighbors = _geometric_touching_neighbors(floor, room, old_rect, new_rect)
            if neighbors:
                return _apply_neighbor_adjustment(floor, room, old_rect, new_rect, neighbors)
    moved = room.model_copy(
        update={"polygon": [_translate_point(point, payload.deltaX, payload.deltaY) for point in room.polygon]}
    )
    _replace_room(floor, moved)
    changed: list[UUID] = [room.id]
    for index, wall in enumerate(floor.walls):
        if wall.id in usage:
            floor.walls[index] = wall.model_copy(
                update={
                    "start": _translate_point(wall.start, payload.deltaX, payload.deltaY),
                    "end": _translate_point(wall.end, payload.deltaX, payload.deltaY),
                }
            )
            changed.append(wall.id)
    return changed


def _resize_point(point: CoordinatePoint, anchor_x: float, anchor_y: float, scale_x: float, scale_y: float) -> CoordinatePoint:
    return CoordinatePoint(
        x=anchor_x + (point.x - anchor_x) * scale_x,
        y=anchor_y + (point.y - anchor_y) * scale_y,
    )


def _resize_room(floor: Floor, target_id: UUID, payload: ResizeRoomPayload) -> list[UUID]:
    room = next((item for item in floor.rooms if item.id == target_id), None)
    if room is None:
        raise EditOperationError("ROOM_NOT_FOUND", "The requested room does not exist.", target_id)
    usage = _room_wall_usage(floor, room)
    anchor_x = payload.anchorX if payload.anchorX is not None else min(point.x for point in room.polygon)
    anchor_y = payload.anchorY if payload.anchorY is not None else min(point.y for point in room.polygon)
    shared = {wid for wid, count in usage.items() if count > 1}
    if shared:
        if payload.neighborPolicy != "adjustAdjacent":
            raise EditOperationError(
                "UNSUPPORTED_TOPOLOGY", "Resizing shared-wall topology requires an approved neighbor policy.", target_id
            )
        old_rect = _room_rect(room)
        if old_rect is None:
            raise EditOperationError("UNSUPPORTED_TOPOLOGY", "Non-rectangular shared-wall resize is unsupported.", target_id)
        xs = [anchor_x + (old_rect[0] - anchor_x) * payload.scaleX, anchor_x + (old_rect[2] - anchor_x) * payload.scaleX]
        ys = [anchor_y + (old_rect[1] - anchor_y) * payload.scaleY, anchor_y + (old_rect[3] - anchor_y) * payload.scaleY]
        new_rect = (min(xs), min(ys), max(xs), max(ys))
        neighbors = [r for r in floor.rooms if r.id != room.id and (set(r.wallIds) & shared)]
        return _apply_neighbor_adjustment(floor, room, old_rect, new_rect, neighbors)
    if payload.neighborPolicy == "adjustAdjacent":
        old_rect = _room_rect(room)
        if old_rect is not None:
            xs = [anchor_x + (old_rect[0] - anchor_x) * payload.scaleX, anchor_x + (old_rect[2] - anchor_x) * payload.scaleX]
            ys = [anchor_y + (old_rect[1] - anchor_y) * payload.scaleY, anchor_y + (old_rect[3] - anchor_y) * payload.scaleY]
            new_rect = (min(xs), min(ys), max(xs), max(ys))
            neighbors = _geometric_touching_neighbors(floor, room, old_rect, new_rect)
            if neighbors:
                return _apply_neighbor_adjustment(floor, room, old_rect, new_rect, neighbors)
    resized = room.model_copy(
        update={
            "polygon": [
                _resize_point(point, anchor_x, anchor_y, payload.scaleX, payload.scaleY)
                for point in room.polygon
            ]
        }
    )
    _replace_room(floor, resized)
    changed: list[UUID] = [room.id]
    for index, wall in enumerate(floor.walls):
        if wall.id in usage:
            old_length = _wall_length(wall)
            resized_wall = wall.model_copy(
                update={
                    "start": _resize_point(wall.start, anchor_x, anchor_y, payload.scaleX, payload.scaleY),
                    "end": _resize_point(wall.end, anchor_x, anchor_y, payload.scaleX, payload.scaleY),
                }
            )
            floor.walls[index] = resized_wall
            new_length = _wall_length(resized_wall)
            for opening_index, opening in enumerate(floor.openings):
                if opening.wallId == wall.id and old_length > EPSILON:
                    ratio = new_length / old_length
                    floor.openings[opening_index] = opening.model_copy(
                        update={"offset": opening.offset * ratio}
                    )
                    changed.append(opening.id)
            changed.append(wall.id)
    return changed


def apply_command(source: PlanGeometry, command: PlanEditCommand) -> tuple[PlanGeometry, list[UUID]]:
    """Return a detached candidate, normalizing numeric/model failures."""

    try:
        return _apply_command(source, command)
    except EditOperationError:
        raise
    except (ArithmeticError, ValidationError, ValueError) as error:
        raise EditOperationError("INVALID_EDIT_PAYLOAD", "The edit produced invalid numeric geometry.") from error


def _apply_command(source: PlanGeometry, command: PlanEditCommand) -> tuple[PlanGeometry, list[UUID]]:
    """Return a fully detached candidate and affected IDs, or raise a structured error."""

    candidate = source.model_copy(deep=True)
    floor = _find_floor(candidate, command.floorId)
    payload = command.typed_payload()
    changed: list[UUID]

    if command.commandType == "addRoom":
        assert isinstance(payload, AddRoomPayload)
        existing = {entity.id for entity in (*floor.rooms, *floor.walls, *floor.openings)}
        additions = [payload.room.id, *(wall.id for wall in payload.walls), *(item.id for item in payload.openings)]
        duplicate = next((entity_id for entity_id in additions if entity_id in existing), None)
        if duplicate is not None or len(additions) != len(set(additions)):
            raise EditOperationError("DUPLICATE_ENTITY_ID", "An added entity ID already exists.", duplicate)
        supplied_walls = {wall.id for wall in payload.walls}
        if not set(payload.room.wallIds).issubset(supplied_walls):
            raise EditOperationError("INVALID_GEOMETRY_REFERENCE", "The new room references an unsupplied wall.")
        floor.rooms.append(payload.room)
        floor.walls.extend(payload.walls)
        floor.openings.extend(payload.openings)
        changed = additions
    elif command.commandType == "removeRoom":
        assert isinstance(payload, RemoveRoomPayload)
        target = next((room for room in floor.rooms if room.id == command.targetId), None)
        if target is None:
            raise EditOperationError("ROOM_NOT_FOUND", "The requested room does not exist.", command.targetId)
        floor.rooms = [room for room in floor.rooms if room.id != target.id]
        still_used = {wall_id for room in floor.rooms for wall_id in room.wallIds}
        removed_walls = set(target.wallIds) - still_used
        orphan_openings = [item for item in floor.openings if item.wallId in removed_walls]
        if orphan_openings and not payload.removeOrphanOpenings:
            raise EditOperationError(
                "INVALID_GEOMETRY_REFERENCE", "Removing the room would orphan openings.", orphan_openings[0].id
            )
        floor.walls = [wall for wall in floor.walls if wall.id not in removed_walls]
        floor.openings = [item for item in floor.openings if item.wallId not in removed_walls]
        changed = [target.id, *removed_walls, *(item.id for item in orphan_openings)]
    elif command.commandType == "moveRoom":
        assert isinstance(payload, MoveRoomPayload) and command.targetId is not None
        changed = _move_room(floor, command.targetId, payload)
    elif command.commandType == "resizeRoom":
        assert isinstance(payload, ResizeRoomPayload) and command.targetId is not None
        changed = _resize_room(floor, command.targetId, payload)
    elif command.commandType == "updateWall":
        assert isinstance(payload, UpdateWallPayload) and command.targetId is not None
        index = next((i for i, item in enumerate(floor.walls) if item.id == command.targetId), None)
        if index is None:
            raise EditOperationError("WALL_NOT_FOUND", "The requested wall does not exist.", command.targetId)
        wall = floor.walls[index]
        changes_endpoints = any(
            value is not None
            for value in (payload.startX, payload.startY, payload.endX, payload.endY)
        )
        if changes_endpoints and any(wall.id in room.wallIds for room in floor.rooms):
            raise EditOperationError(
                "UNSUPPORTED_TOPOLOGY",
                "Referenced wall endpoints cannot be changed without an approved room-topology policy.",
                wall.id,
            )
        floor.walls[index] = wall.model_copy(
            update={
                "start": CoordinatePoint(
                    x=wall.start.x if payload.startX is None else payload.startX,
                    y=wall.start.y if payload.startY is None else payload.startY,
                ),
                "end": CoordinatePoint(
                    x=wall.end.x if payload.endX is None else payload.endX,
                    y=wall.end.y if payload.endY is None else payload.endY,
                ),
                "thickness": wall.thickness if payload.thickness is None else payload.thickness,
            }
        )
        changed = [wall.id]
    elif command.commandType == "addOpening":
        assert isinstance(payload, AddOpeningPayload)
        if any(item.id == payload.opening.id for item in floor.openings):
            raise EditOperationError("DUPLICATE_ENTITY_ID", "The opening ID already exists.", payload.opening.id)
        floor.openings.append(payload.opening)
        changed = [payload.opening.id, payload.opening.wallId]
    elif command.commandType == "moveOpening":
        assert isinstance(payload, MoveOpeningPayload) and command.targetId is not None
        index = next((i for i, item in enumerate(floor.openings) if item.id == command.targetId), None)
        if index is None:
            raise EditOperationError("OPENING_NOT_FOUND", "The requested opening does not exist.", command.targetId)
        opening = floor.openings[index]
        floor.openings[index] = opening.model_copy(update={"offset": payload.offset})
        changed = [opening.id, opening.wallId]
    else:  # removeOpening; commandType has already been exhaustively validated.
        assert command.targetId is not None
        opening = next((item for item in floor.openings if item.id == command.targetId), None)
        if opening is None:
            raise EditOperationError("OPENING_NOT_FOUND", "The requested opening does not exist.", command.targetId)
        floor.openings = [item for item in floor.openings if item.id != opening.id]
        changed = [opening.id, opening.wallId]

    validate_candidate_structure(candidate)
    return candidate, list(dict.fromkeys(changed))
