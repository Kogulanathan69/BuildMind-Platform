import json
from uuid import uuid4

import pytest
from shapely.geometry import Polygon

from app.geometry.contract_v3 import (
    DESIGN_DEFAULTS, GeometryV3, Pt, Site, SiteEdge, canonical_bytes, integrity_hash, upgrade_v01, verify,
)
from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
from tests.architecture.test_architectural_engine import _legacy_defect_geometry
from tests.v3.test_generation_v3 import payload


@pytest.fixture(scope="module")
def engine_alternative():
    result = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(payload(floors=2, programme=[
        ("bedroom", 3, 3), ("bedroom", 3, 3, 1), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5),
        ("bathroom", 2, 2), ("bathroom", 2, 2, 1), ("staircase", 2.4, 3.6), ("staircase", 2.4, 3.6, 1)]))))
    assert result["outcome"] == "SUCCESS", result.get("reasonCode")
    return result["alternatives"][0]


def _site():
    ring = [(0, 0), (20, 0), (20, 30), (0, 30)]
    return Site(parcel=[Pt(x=x, y=y) for x, y in ring],
                edges=[SiteEdge(index=i, role=r, lengthM=l) for i, (r, l) in enumerate(
                    [("FRONT", 20), ("SIDE", 30), ("REAR", 20), ("SIDE", 30)])],
                northBearingDeg=0.0, northReference="GRID", boundaryProvenance="SURVEY_EXTRACTED", landAreaM2=600.0)


def test_upgrade_of_engine_output_is_complete_and_consistent(engine_alternative):
    geo = engine_alternative["geometry"]
    doc = upgrade_v01(geo, algorithm_version=engine_alternative["algorithmVersion"],
                      source_geometry_hash=engine_alternative["validation"]["geometryHash"], site=_site())
    assert doc.schemaVersion == "bm-geometry/3.0" and verify(doc)
    assert [lv.level for lv in doc.levels] == [0, 1]
    assert doc.levels[1].finishedFloorLevelM == pytest.approx(DESIGN_DEFAULTS["plinthM"] + DESIGN_DEFAULTS["floorToFloorM"])
    assert doc.levels[0].source == "DESIGN_DEFAULT" and "floorToFloorM" in doc.provenance.designDefaultsUsed
    # floorAreaM2 ambiguity resolved: the server metric equals gross, never the room-polygon sum
    assert engine_alternative["metrics"]["floorAreaM2"] == pytest.approx(doc.areas.grossFloorAreaM2, abs=0.01)
    assert doc.provenance.legacyFloorAreaM2Meaning == "GROSS_FLOOR_AREA"
    assert doc.areas.grossFloorAreaM2 > doc.areas.roomPolygonAreaM2 > doc.areas.netUsableM2 > 0
    assert doc.areas.coveragePercent == pytest.approx(doc.areas.footprintGrossM2 / 600 * 100, rel=1e-6)
    assert doc.areas.regulatoryAreaDefinitionReviewed is False
    # every source opening is present with a type mark, a height and (doors) a swing into a real space
    src = {o["id"] for f in geo["floors"] for o in f["openings"]}
    out = [o for f in doc.floors for o in f.openings]
    assert {o.id for o in out} == src
    space_ids = {s.id for f in doc.floors for s in f.spaces}
    for o in out:
        assert o.typeMark[0] == ("D" if o.kind == "door" else "W") and o.heightM > 0
        if o.kind == "door":
            assert o.swing is not None and o.swing.intoSpaceId in space_ids and o.sillM == 0
    # same type ⇒ same mark, different size ⇒ different mark
    by_mark = {}
    for o in out:
        by_mark.setdefault(o.typeMark, set()).add((o.widthM, o.heightM, o.sillM))
    assert all(len(v) == 1 for v in by_mark.values())
    # space codes unique, wall kinds present, furniture inside its space
    codes = [s.code for f in doc.floors for s in f.spaces]
    assert len(codes) == len(set(codes))
    assert {w.kind for f in doc.floors for w in f.walls} == {"EXTERIOR", "INTERIOR"}
    spaces = {s.id: Polygon([(p.x, p.y) for p in s.polygon]) for f in doc.floors for s in f.spaces}
    assert any(f.furniture for f in doc.floors)
    for f in doc.floors:
        for item in f.furniture:
            box = Polygon([(item.x0, item.y0), (item.x1, item.y0), (item.x1, item.y1), (item.x0, item.y1)])
            assert spaces[item.spaceId].buffer(1e-6).covers(box)
    assert {c.id for c in doc.sectionCuts} == {"A-A", "B-B"}


def test_design_inputs_replace_defaults_and_are_labelled(engine_alternative):
    doc = upgrade_v01(engine_alternative["geometry"], design={"floorToFloorM": 3.3, "plinthM": 0.6})
    assert doc.levels[1].finishedFloorLevelM == pytest.approx(3.9)
    assert doc.levels[0].source == "DESIGN_INPUT"
    assert "floorToFloorM" not in doc.provenance.designDefaultsUsed


def test_legacy_job_semantics_and_residual_space_are_explicit():
    geo = {"projectId": str(uuid4()), "planId": str(uuid4()), "landRevisionId": str(uuid4()),
           "requirementsRevisionId": str(uuid4()), "schemaVersion": "0.1-draft", **_legacy_defect_geometry()}
    doc = upgrade_v01(geo, algorithm_version="captain-generation-adapter/1+d04")
    assert doc.provenance.legacyFloorAreaM2Meaning == "ROOM_POLYGON_SUM"
    assert doc.areas.roomPolygonAreaM2 == pytest.approx(44.25, abs=0.01)
    assert "UNASSIGNED_ENCLOSED_AREA" in doc.provenance.warnings
    assert doc.areas.landAreaM2 is None and doc.areas.coveragePercent is None  # no site → no invented ratio
    assert upgrade_v01(geo).provenance.legacyFloorAreaM2Meaning == "UNKNOWN"


def test_hash_is_deterministic_canonical_and_tamper_evident(engine_alternative):
    a = upgrade_v01(engine_alternative["geometry"], site=_site())
    b = upgrade_v01(json.loads(json.dumps(engine_alternative["geometry"])), site=_site())
    assert a.integrityHash == b.integrityHash and canonical_bytes(a) == canonical_bytes(b)
    raw = canonical_bytes(a)
    assert b" " not in raw[:200] and raw.startswith(b"{")
    tampered = json.loads(a.model_dump_json())
    tampered["areas"]["grossFloorAreaM2"] += 1
    assert not verify(tampered)
    assert verify(json.loads(a.model_dump_json()))
    # round-trip through the strict model keeps the hash
    again = GeometryV3.model_validate_json(a.model_dump_json())
    assert integrity_hash(again) == a.integrityHash


def test_revision_chain(engine_alternative):
    first = upgrade_v01(engine_alternative["geometry"])
    second = upgrade_v01(engine_alternative["geometry"], revision=2, parent_integrity_hash=first.integrityHash)
    assert second.parentIntegrityHash == first.integrityHash and second.integrityHash != first.integrityHash


def test_upgrade_route_is_authenticated_and_returns_verifiable_v3(engine_alternative):
    from tests.v3.test_generation_v3 import _client, _post

    c = _client()
    body = {"schemaVersion": "captain-geometry-upgrade/3", "geometry": engine_alternative["geometry"],
            "algorithmVersion": engine_alternative["algorithmVersion"],
            "land": payload()["input"]["land"], "site": payload()["site"]}
    assert _post(c, "/internal/v3/geometry/upgrade", body, token=None).status_code == 401
    doc = _post(c, "/internal/v3/geometry/upgrade", body).json()
    assert doc["schemaVersion"] == "bm-geometry/3.0" and verify(doc)
    assert doc["site"]["edges"][0]["role"] == "FRONT" and doc["areas"]["landAreaM2"] == 600
    assert _post(c, "/internal/v3/geometry/upgrade", {**body, "geometry": {"floors": "x"}}).status_code == 422
