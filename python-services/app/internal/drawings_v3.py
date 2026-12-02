"""Internal route model: render the drawing package of an authoritative bm-geometry/3.x revision (WP06-WP08, WP11).

Returns every artifact with its SHA-256, size and the geometry hash it was rendered from. The caller (the .NET
artifact job) stores the bytes; this service never writes files or exposes paths.
"""
from __future__ import annotations

import base64
from datetime import date
from typing import Annotated, Literal

from pydantic import Field

from app.geometry.footprint.contracts import ContractModel

Kind = Literal["PDF_A3", "PDF_A1", "DXF", "SVG"]


class DrawingsRenderRequestV3(ContractModel):
    schemaVersion: Literal["captain-drawings-render/3"]
    geometry: dict
    projectName: Annotated[str, Field(min_length=1, max_length=120)]
    drawingDate: date
    kinds: list[Kind] = Field(default_factory=lambda: ["PDF_A3", "PDF_A1", "DXF", "SVG"], min_length=1, max_length=4)
    evidence: dict | None = None  # captain-regulation-validation/3 report document, drawn as the evidence summary


def render_drawings_request(req: DrawingsRenderRequestV3) -> dict:
    from app.drawings.package import DRAWINGS_VERSION, build

    arts = build(req.geometry, project_name=req.projectName, date=req.drawingDate.isoformat(), kinds=tuple(req.kinds),
                 evidence=req.evidence)
    return {
        "schemaVersion": "captain-drawings-result/3",
        "drawingsVersion": DRAWINGS_VERSION,
        "planId": req.geometry["planId"],
        "revision": req.geometry["revision"],
        "geometryHash": req.geometry["integrityHash"],
        "artifacts": [{"kind": a.kind, "fileName": a.filename, "mediaType": a.media_type, "sizeBytes": len(a.data),
                       "sha256": a.sha256, "contentBase64": base64.b64encode(a.data).decode("ascii")} for a in arts],
    }
