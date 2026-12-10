from shapely.geometry import Polygon

from app.geometry.envelope_v3 import EnvelopeInput, Exclusion, RequestedProgramme, compute_envelope
from app.regulations.v3 import ProjectContext, authoritative_rules, resolve_applicability
from tests.v3.fixtures import JURISDICTION, ON_DATE, full_synthetic_set, rule

RECT = ((0.0, 0.0), (15.0, 0.0), (15.0, 25.0), (0.0, 25.0))  # 375 m², edge 0 = road
RECT_ROLES = ("FRONT", "SIDE", "REAR", "SIDE")


def applicability(rules, **ctx):
    usable, _ = authoritative_rules(rules)
    return resolve_applicability(usable, ProjectContext(jurisdictionId=ctx.pop("jurisdictionId", JURISDICTION),
                                                        onDate=ON_DATE, **ctx))


def run(rules=None, parcel=RECT, roles=RECT_ROLES, **kw):
    rules = full_synthetic_set() if rules is None else rules
    return compute_envelope(EnvelopeInput(parcel=parcel, edgeRoles=roles, applicability=applicability(rules), **kw))


def test_scenario_a_rectangle_with_full_synthetic_rules_is_feasible_with_evidence():
    r = run(programme=RequestedProgramme(groundGrossM2=120, totalGrossM2=200, floors=2))
    # Height rule applies but no floor-to-floor design input → review, never a default height
    assert r.status == "REVIEW_REQUIRED"
    assert "FLOOR_HEIGHT_NOT_ESTABLISHED" in r.diagnostics
    env = Polygon(r.envelopeParts[0])
    # front 3, rear 2, sides 1 → 13 × 20 inner rectangle (rounded offset corners only add area at convex corners: none here)
    assert abs(env.area - 13 * 20) < 0.05
    # Conservative offset: never closer than the setback, and within 1 mm of it.
    minx, miny, maxx, maxy = env.bounds
    assert 1.0 <= minx < 1.001 and 3.0 <= miny < 3.001 and 13.999 < maxx <= 14.0 and 22.999 < maxy <= 23.0
    assert abs(r.maxFootprintM2 - 0.6 * 375) < 1e-6  # coverage cap below envelope area
    assert abs(r.maxGrossFloorAreaM2 - 1.5 * 375) < 1e-6
    assert r.syntheticEvidence and "SYNTHETIC_REGULATORY_EVIDENCE" in r.diagnostics
    applied = {e.category: e for e in r.evidence if e.status == "APPLIED"}
    assert applied["SETBACK_FRONT"].ruleId == "SYN-SETBACK_FRONT" and applied["SETBACK_FRONT"].edges == (0,)
    assert applied["SETBACK_SIDE"].edges == (1, 3)


def test_feasible_when_design_height_supplied():
    r = run(programme=RequestedProgramme(groundGrossM2=120, totalGrossM2=200, floors=2, floorToFloorM=3.2))
    # The height datum still needs a reviewer, so the honest outcome stays REVIEW_REQUIRED...
    assert r.status == "REVIEW_REQUIRED" and "HEIGHT_DATUM_REVIEW" in r.diagnostics
    assert r.maxFloors == 3
    # ...and without a height rule the same programme is FEASIBLE against the evaluated rules.
    rules = [x for x in full_synthetic_set() if x.category != "BUILDING_HEIGHT_MAX"]
    r2 = run(rules=rules, programme=RequestedProgramme(groundGrossM2=120, totalGrossM2=200, floors=2))
    assert r2.status == "FEASIBLE"
    assert "BUILDING_HEIGHT_MAX" in r2.notEvaluated
    assert "PRELIMINARY_NOT_APPROVAL" in r2.diagnostics


def test_scenario_b_irregular_polygon_uses_true_geometry():
    trapezoid = ((0.0, 0.0), (20.0, 0.0), (16.0, 18.0), (3.0, 22.0))
    r = run(rules=[x for x in full_synthetic_set() if x.category != "BUILDING_HEIGHT_MAX"],
            parcel=trapezoid, roles=("FRONT", "SIDE", "REAR", "SIDE"))
    env = Polygon(r.envelopeParts[0])
    parcel = Polygon(trapezoid)
    assert parcel.contains(env)
    # every envelope point keeps at least the side setback from every edge
    assert parcel.exterior.distance(env) >= 1.0 - 1e-6
    # not a bounding-box shrink: envelope is not axis-aligned rectangle
    assert abs(env.area - env.minimum_rotated_rectangle.area) > 1.0


def test_scenario_e_insufficient_land_is_infeasible():
    tiny = ((0.0, 0.0), (5.0, 0.0), (5.0, 5.0), (0.0, 5.0))
    r = run(parcel=tiny)
    assert r.status == "INFEASIBLE" and "ENVELOPE_EMPTY" in r.diagnostics
    r = run(programme=RequestedProgramme(groundGrossM2=300, totalGrossM2=300, floors=1, floorToFloorM=3))
    assert r.status == "INFEASIBLE" and "FOOTPRINT_EXCEEDS_CAPACITY" in r.diagnostics
    r = run(programme=RequestedProgramme(groundGrossM2=200, totalGrossM2=700, floors=2, floorToFloorM=3))
    assert "GFA_EXCEEDS_CAPACITY" in r.diagnostics


def test_min_plot_area_rule():
    r = run(rules=[*full_synthetic_set(), rule("MIN_PLOT_AREA", 400)])
    assert r.status == "INFEASIBLE" and "PLOT_BELOW_MINIMUM" in r.diagnostics


def test_scenario_g_missing_setback_evidence_gives_no_envelope_and_no_default():
    rules = [x for x in full_synthetic_set() if x.category != "SETBACK_REAR"]
    r = run(rules=rules)
    assert r.status == "REVIEW_REQUIRED"
    assert r.envelopeParts == () and r.envelopeAreaM2 is None
    assert "SETBACK_NOT_ESTABLISHED" in r.diagnostics
    assert r.maxFootprintM2 is None  # coverage cap without an envelope is not offered as a footprint


def test_scenario_g_no_rules_at_all():
    r = run(rules=[])
    assert r.status == "REVIEW_REQUIRED"
    assert {"SETBACK_NOT_ESTABLISHED", "CAPACITY_NOT_ESTABLISHED"} <= set(r.diagnostics)
    assert not r.syntheticEvidence


def test_scenario_h_unresolved_jurisdiction():
    usable, _ = authoritative_rules(full_synthetic_set())
    app = resolve_applicability(usable, ProjectContext(jurisdictionId=None, onDate=ON_DATE))
    r = compute_envelope(EnvelopeInput(parcel=RECT, edgeRoles=RECT_ROLES, applicability=app))
    assert r.status == "REVIEW_REQUIRED" and "RULE_UNRESOLVED" in r.diagnostics
    assert all(e.status in ("UNRESOLVED",) for e in r.evidence if e.category.startswith("SETBACK"))


def test_conflicting_rules_require_review():
    rules = [*full_synthetic_set(), rule("SETBACK_FRONT", 4.5, rule_id="SYN-OTHER-FRONT")]
    r = run(rules=rules)
    assert r.status == "REVIEW_REQUIRED" and "RULE_CONFLICT" in r.diagnostics
    assert r.envelopeParts == ()


def test_unknown_edge_role_blocks_the_envelope():
    r = run(roles=("FRONT", "UNKNOWN", "REAR", "SIDE"))
    assert r.status == "REVIEW_REQUIRED" and "EDGE_ROLE_UNRESOLVED" in r.diagnostics
    assert r.envelopeParts == ()
    assert run(roles=("FRONT", "SIDE", "REAR")).diagnostics[0] == "EDGE_ROLES_INCOMPLETE"


def test_road_reservation_needs_centreline_and_removes_area():
    rules = [x for x in full_synthetic_set() if x.category != "BUILDING_HEIGHT_MAX"] + [rule("ROAD_RESERVATION", 6.0)]
    r = run(rules=rules)
    assert r.status == "REVIEW_REQUIRED" and "ROAD_CENTRELINE_NOT_ESTABLISHED" in r.diagnostics
    r = run(rules=rules, roadCentrelines=(((-5.0, -4.0), (20.0, -4.0)),))
    env = Polygon(r.envelopeParts[0])
    assert env.bounds[1] >= 2.0 - 1e-6  # 6 m from centreline at y=-4 → y ≥ 2 (front setback already gives 3)
    assert r.status == "FEASIBLE"
    r = run(rules=rules, roadCentrelines=(((-5.0, -1.0), (20.0, -1.0)),))
    assert Polygon(r.envelopeParts[0]).bounds[1] >= 5.0 - 1e-6  # reservation now dominates the front setback


def test_easement_exclusion_and_disconnected_envelope():
    rules = [x for x in full_synthetic_set() if x.category != "BUILDING_HEIGHT_MAX"]
    strip = Exclusion("EASEMENT", ((0.0, 11.0), (15.0, 11.0), (15.0, 13.0), (0.0, 13.0)), "SURVEY_EXTRACTED", "Drain easement")
    r = run(rules=rules, exclusions=(strip,))
    assert r.status == "REVIEW_REQUIRED" and "ENVELOPE_DISCONNECTED" in r.diagnostics
    assert len(r.envelopeParts) == 2
    corner = Exclusion("NO_BUILD_ZONE", ((10.0, 18.0), (15.0, 18.0), (15.0, 25.0), (10.0, 25.0)), "USER_DECLARED")
    r = run(rules=rules, exclusions=(corner,))
    assert len(r.envelopeParts) == 1 and r.status == "REVIEW_REQUIRED"  # user-declared zone needs review
    assert abs(r.envelopeAreaM2 - (260 - 4 * 5)) < 0.05


def test_real_rules_never_reach_the_envelope_during_hold():
    real = [rule(x.category, x.value, rule_id=f"REAL-{x.category}", synthetic=False) for x in full_synthetic_set()]
    r = run(rules=real)
    assert r.status == "REVIEW_REQUIRED" and r.envelopeParts == ()


# ---------------------------------------------------------------- WP06: drawable layers for the customer viewer
def envelope_request(rules=None, parcel=RECT, roles=RECT_ROLES, **site_extra):
    import json

    from app.internal.generation_v3 import EnvelopeEvaluationRequestV3, evaluate_envelope_request

    rules = full_synthetic_set() if rules is None else rules
    ring = [*parcel, parcel[0]]
    return evaluate_envelope_request(EnvelopeEvaluationRequestV3.model_validate_json(json.dumps({
        "schemaVersion": "captain-envelope-evaluate/3", "projectId": "p", "landRevisionId": "l",
        "land": {"schemaVersion": "metric-land/0.1-draft",
                 "coordinateSystem": {"type": "localCartesian", "unit": "m", "origin": {"x": 0.0, "y": 0.0},
                                      "xDirection": "right", "yDirection": "up"},
                 "boundary": {"exterior": [{"x": x, "y": y} for x, y in ring], "holes": []}},
        "site": {"northBearingDeg": 0.0, "boundaryProvenance": "SURVEY_EXTRACTED", "edgeRoles": list(roles), **site_extra},
        "regulation": {"jurisdictionId": JURISDICTION, "onDate": str(ON_DATE),
                       "rules": [json.loads(r.model_dump_json()) for r in rules]},
    })))


def test_envelope_layers_draw_the_actual_parcel_edges_and_applied_setback_bands():
    layers = envelope_request()["layers"]
    assert [(p["x"], p["y"]) for p in layers["parcel"]] == list(RECT)
    assert [e["role"] for e in layers["edges"]] == list(RECT_ROLES)
    assert layers["edges"][0]["lengthM"] == 15.0 and layers["edges"][1]["lengthM"] == 25.0

    parcel, envelope = Polygon(RECT), Polygon([(p["x"], p["y"]) for p in layers["envelope"][0]])
    assert {b["category"] for b in layers["setbacks"]} == {"SETBACK_FRONT", "SETBACK_REAR", "SETBACK_SIDE"}
    front = [b for b in layers["setbacks"] if b["category"] == "SETBACK_FRONT"]
    assert len(front) == 1 and front[0]["edgeIndex"] == 0 and front[0]["distanceM"] == 3.0 and front[0]["synthetic"]
    for band in layers["setbacks"]:
        strip = Polygon([(p["x"], p["y"]) for p in band["polygon"]])
        assert strip.within(parcel.buffer(1e-6))              # a band only ever removes land inside the parcel
        assert strip.intersection(envelope).area < 1e-6       # and never overlaps what is left buildable
        assert band["ruleId"] and band["ruleVersion"]         # every band names the rule it came from


def test_envelope_layers_name_what_is_missing_instead_of_drawing_a_representative_band():
    no_front = [r for r in full_synthetic_set() if r.category != "SETBACK_FRONT"]
    layers = envelope_request(rules=no_front)["layers"]
    assert "SETBACK_FRONT" not in {b["category"] for b in layers["setbacks"]}
    assert "SETBACK_FRONT" in layers["missing"]
    assert layers["envelope"] == []                           # no envelope without the front setback, and no guess


def test_envelope_layers_carry_declared_exclusions_with_their_provenance():
    layers = envelope_request(exclusions=[{"kind": "EASEMENT", "label": "Drain reserve", "provenance": "USER_DECLARED",
                                           "polygon": [{"x": 0.0, "y": 10.0}, {"x": 15.0, "y": 10.0},
                                                       {"x": 15.0, "y": 12.0}, {"x": 0.0, "y": 12.0}]}])["layers"]
    assert [(a["kind"], a["provenance"]) for a in layers["restrictedAreas"]] == [("EASEMENT", "USER_DECLARED")]
    for part in layers["envelope"]:
        assert Polygon([(p["x"], p["y"]) for p in part]).intersection(
            Polygon([(0, 10), (15, 10), (15, 12), (0, 12)])).area < 1e-6
