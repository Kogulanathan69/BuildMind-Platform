"""Drawing package builder: bm-geometry document -> A3 PDF, A1 PDF, DXF and SVG artifacts (one drawing model)."""
from __future__ import annotations

import hashlib
from dataclasses import dataclass

from app.drawings import layout as L
from app.drawings.dxf import views_dxf
from app.drawings.pdf import sheets_pdf
from app.drawings.svg import sheet_svg

DRAWINGS_VERSION = "bm-drawings/3"


@dataclass
class Artifact:
    kind: str  # PDF_A3 | PDF_A1 | DXF | SVG
    filename: str
    media_type: str
    data: bytes

    @property
    def sha256(self) -> str:
        return hashlib.sha256(self.data).hexdigest()


def meta_of(doc: dict) -> dict:
    return {"planId": doc["planId"], "projectId": doc["projectId"], "revision": doc["revision"],
            "geometryHash": doc["integrityHash"], "schemaVersion": doc["schemaVersion"], "drawingsVersion": DRAWINGS_VERSION}


def build(doc: dict, *, project_name: str, date: str, kinds=("PDF_A3", "PDF_A1", "DXF", "SVG"),
          evidence: dict | None = None) -> list[Artifact]:
    from app.geometry.contract_v3 import ACCEPTED_SCHEMA_VERSIONS, verify

    if doc.get("schemaVersion") not in ACCEPTED_SCHEMA_VERSIONS or not verify(doc):
        raise ValueError("drawings require an intact bm-geometry/3.x document (integrity hash mismatch)")
    meta = meta_of(doc)
    project = L.Project(name=project_name, reference=doc["projectId"][:8].upper(), date=date, revision=doc["revision"],
                        geometry_hash=doc["integrityHash"], plan_id=doc["planId"],
                        synthetic_evidence=bool((doc.get("envelope") or {}).get("syntheticEvidence")))
    from app.geometry.planning_frame import level_document, plan_angle

    # Drawings are laid out square to the building; the north arrow turns instead.
    angle = plan_angle(doc["floors"])
    square = {**level_document(doc, angle), "integrityHash": doc["integrityHash"]} if angle else doc
    packages = L.compose(square, project, evidence)
    stem = f"buildmind-{doc['planId'][:8]}-r{doc['revision']}"
    out: list[Artifact] = []
    if "PDF_A3" in kinds:
        out.append(Artifact("PDF_A3", f"{stem}-A3.pdf", "application/pdf",
                            sheets_pdf(packages["A3"], meta, f"{project_name} — A3 drawing package")))
    if "PDF_A1" in kinds:
        out.append(Artifact("PDF_A1", f"{stem}-A1.pdf", "application/pdf",
                            sheets_pdf(packages["A1"], meta, f"{project_name} — A1 consolidated sheet")))
    if "DXF" in kinds:
        drawing_views = [pv.view for s in packages["A1"] for pv in s.views]
        out.append(Artifact("DXF", f"{stem}.dxf", "application/dxf", views_dxf(drawing_views, meta).encode("ascii")))
    if "SVG" in kinds:
        # one SVG per A3 sheet, bundled as a single multi-sheet SVG document set (zip-free: concatenated XML is not
        # valid), so the artifact is the ground-floor plan sheet plus a manifest of the others.
        for s in packages["A3"]:
            out.append(Artifact("SVG", f"{stem}-{s.number}.svg", "image/svg+xml", sheet_svg(s, meta).encode("utf-8")))
    return out
