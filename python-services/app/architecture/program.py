"""Architectural space programme: turns requested room slots into sized, zoned spaces.

Every number here is a configurable CONCEPT-DESIGN DEFAULT (furniture-driven room sizes, corridor width, wall
thickness). None of them is a statutory requirement. Customer/policy minimum and maximum dimensions always win over
the defaults: a default can only enlarge a room up to the customer's maximum, never shrink it below their minimum.
"""
from dataclasses import dataclass, field
from typing import Iterable
from uuid import UUID

DESIGN_DEFAULTS_VERSION = "bm-architectural-defaults/1"

# Preferred clear sizes (width along the corridor, depth away from it), metres. Furniture-driven concept defaults.
PREFERRED_SIZE_M: dict[str, tuple[float, float]] = {
    "livingRoom": (4.2, 4.8),
    "diningRoom": (3.0, 3.6),
    "kitchen": (2.7, 3.6),
    "bedroom": (3.0, 3.6),
    "bathroom": (1.8, 2.4),
    "study": (2.7, 3.0),
    "utility": (1.8, 2.4),
    "storeRoom": (1.5, 2.1),
    "garage": (3.0, 5.5),
    "veranda": (3.0, 2.4),
    "balcony": (3.0, 1.5),
    "staircase": (2.4, 3.6),
}
MASTER_BEDROOM_SIZE_M = (3.6, 3.9)

# Minimum sizes needed to fit the furniture set in app.architecture.furniture with clearances (concept defaults).
FURNITURE_MIN_M: dict[str, tuple[float, float]] = {
    "livingRoom": (3.0, 3.3),
    "diningRoom": (2.4, 2.7),
    "kitchen": (2.1, 2.7),
    "bedroom": (2.7, 3.0),
    "bathroom": (1.5, 2.1),
    "study": (2.1, 2.4),
    "utility": (1.5, 1.8),
    "storeRoom": (1.2, 1.5),
    "garage": (2.7, 5.0),
    "veranda": (1.8, 1.8),
    "balcony": (1.2, 1.2),
    "staircase": (2.4, 2.4),
}

PUBLIC = "public"
SERVICE = "service"
PRIVATE = "private"
ZONE = {
    "livingRoom": PUBLIC, "diningRoom": PUBLIC, "veranda": PUBLIC, "garage": PUBLIC,
    "kitchen": SERVICE, "utility": SERVICE, "storeRoom": SERVICE, "bathroom": SERVICE,
    "bedroom": PRIVATE, "study": PRIVATE, "balcony": PRIVATE, "staircase": SERVICE,
}
HABITABLE = frozenset({"livingRoom", "diningRoom", "kitchen", "bedroom", "study"})
WET = frozenset({"bathroom", "kitchen", "utility"})
# Rooms that may absorb extra width when a band must be stretched to the building width (in priority order).
STRETCH_PRIORITY = ("livingRoom", "bedroom", "diningRoom", "study", "kitchen", "veranda", "garage")


@dataclass(frozen=True)
class DesignDefaults:
    corridorWidthM: float = 1.2
    exteriorWallM: float = 0.23
    interiorWallM: float = 0.115
    maxBandDepthM: float = 5.4
    maxStretchRatio: float = 2.2
    bandStretchLimit: float = 1.25
    minNetToGross: float = 0.62
    maxCirculationShare: float = 0.25
    minDoorWidthM: float = 0.0  # accessibility requirement: raises every door to at least this width


@dataclass(frozen=True)
class Space:
    slot_id: UUID
    room_type: str
    level: int
    min_w: float
    min_d: float
    pref_w: float
    pref_d: float
    max_w: float | None = None
    max_d: float | None = None
    master: bool = False

    @property
    def pref_area(self) -> float:
        return self.pref_w * self.pref_d

    @property
    def zone(self) -> str:
        return ZONE.get(self.room_type, SERVICE)


@dataclass
class SpaceProgramme:
    floors: dict[int, list[Space]] = field(default_factory=dict)
    assumptions: list[str] = field(default_factory=list)

    @property
    def spaces(self) -> list[Space]:
        return [s for level in sorted(self.floors) for s in self.floors[level]]


def _clamp(value: float, low: float, high: float | None) -> float:
    value = max(value, low)
    return min(value, high) if high is not None and high >= low else value


def build_programme(slots: Iterable[object]) -> SpaceProgramme:
    """slots: objects with slotId, roomType, dimensions(minWidthM, minDepthM, maxWidthM?, maxDepthM?), floorLevel?.

    Room counts are preserved exactly: one Space per slot, nothing merged or dropped.
    """
    programme = SpaceProgramme()
    bedroom_seen: dict[int, bool] = {}
    for slot in sorted(slots, key=lambda s: (getattr(s, "floorLevel", 0), s.roomType, str(s.slotId))):
        level = int(getattr(slot, "floorLevel", 0) or 0)
        dims = slot.dimensions
        room_type = slot.roomType
        master = room_type == "bedroom" and not any(bedroom_seen.values())
        if room_type == "bedroom":
            bedroom_seen[level] = True
        pref = MASTER_BEDROOM_SIZE_M if master else PREFERRED_SIZE_M.get(room_type, (dims.minWidthM, dims.minDepthM))
        furniture = FURNITURE_MIN_M.get(room_type, (0.0, 0.0))
        # The customer's minimum is authoritative; the furniture minimum is a design default that can raise it.
        min_small = max(min(dims.minWidthM, dims.minDepthM), min(furniture))
        min_large = max(max(dims.minWidthM, dims.minDepthM), max(furniture))
        if room_type == "staircase":  # stair dimensions are taken exactly as configured
            min_small, min_large = min(dims.minWidthM, dims.minDepthM), max(dims.minWidthM, dims.minDepthM)
            pref = (min_small, min_large)
        max_w = getattr(dims, "maxWidthM", None)
        max_d = getattr(dims, "maxDepthM", None)
        pref_w = _clamp(min(pref), min_small, max_w)
        pref_d = _clamp(max(pref), min_large, max_d)
        programme.floors.setdefault(level, []).append(Space(
            slot_id=slot.slotId, room_type=room_type, level=level,
            min_w=min_small, min_d=min_large, pref_w=pref_w, pref_d=pref_d,
            max_w=max_w, max_d=max_d, master=master,
        ))
    programme.assumptions.append(
        f"Room sizes use concept-design defaults ({DESIGN_DEFAULTS_VERSION}) raised from your minimum dimensions; "
        "they are not statutory minimums."
    )
    return programme


def target_gross_area(programme: SpaceProgramme, defaults: DesignDefaults) -> float:
    """Disclosed concept budget: preferred room areas plus circulation and wall allowances (not the land area)."""
    net = sum(s.pref_area for s in programme.spaces)
    return net * (1.0 + defaults.maxCirculationShare * 0.6) * 1.08


SIZING_LEVELS = (1.0, 0.5, 0.0)  # preferred -> halfway -> customer/furniture minimum


def scaled(programme: SpaceProgramme, level: float) -> SpaceProgramme:
    """Same rooms, preferred sizes moved towards the minimums. Counts and minimums are never reduced."""
    from dataclasses import replace

    floors = {
        lvl: [replace(s, pref_w=s.min_w + (s.pref_w - s.min_w) * level, pref_d=s.min_d + (s.pref_d - s.min_d) * level)
              for s in spaces]
        for lvl, spaces in programme.floors.items()
    }
    return SpaceProgramme(floors, list(programme.assumptions))
