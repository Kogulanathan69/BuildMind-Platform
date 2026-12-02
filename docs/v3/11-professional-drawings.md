# 11 — Professional Drawings (Modules 13, 14, 16, 17)

Code (frontend): `src/app/shared/plan/drawing-conventions.ts` (pure, spec'd), `drawing-export.ts` (A3 sheets), `building-model.ts`
(section cut placement). Sample: `samples/v3/v3-two-storey.pdf` in the milestone package (synthetic fixture data).

| Gap (doc 02) | Implementation | Evidence |
| --- | --- | --- |
| G1 north arrow | Drawn on site and plan sheets when `northBearingDeg` is known (grid north note); otherwise "North not established" | spec + render |
| G2 road/setbacks/envelope | Site sheet: "ROAD (confirmed frontage)" at FRONT edges, V3 envelope dashed, measured building-to-boundary offsets (mm), legend | spec + render |
| G3 coverage/FAR | Calculation block on site sheet and schedules (formula, values, "Limits: not established") | spec |
| G4 opening type marks | Building-wide D1…/W1… (same grouping as `bm-geometry/3.0`) on plans; grouped Door/Window schedules (type, W, H, sill, description, count, area) | spec + render |
| G5 dimensions | Three tiers (openings, rooms, overall) in whole mm, oblique ticks | spec + render |
| G6 section markers | A/B bubbles with view arrows at the exact cut positions used by the section drawings; line drawn outside the building | spec + render |
| G7 stairs | Tread numbers, arrow head, UP/DN | spec + render |
| G10 (part) | Section cut placed clear of walls parallel to the cut, so the section shows rooms instead of a solid wall face | spec + render |
| G11 legend | Site sheet | render |
| G12 review boxes | Architect/Engineer boxes, always "Not reviewed", unsigned | spec |
| G13 view titles | Underlined title, scale, gross area | spec + render |

Not yet closed: G8 voids, G9 elevation opening frames + level datum symbols, G10 slab/ground hatch, G14 embedded fonts (viewers using a
substitute font may drop "²"; the text layer is correct), G15 A1 composite, G16 server-side package (M23), G17 location map, G18 parking/access.
DXF/SVG still carry per-opening geometry without type marks/mm dimension entities (M22).
