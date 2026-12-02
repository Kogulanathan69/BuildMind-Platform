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
| G9 elevations | Window frames, glazing line, mullion (> 1.0 m), projecting sill; exterior doors with frame and opening chevron (2D only: 3D input unchanged) | spec + render (`0061d77`) |
| G10 sections | Cut clear of parallel walls; level datum symbols (mm), vertical mm level chain, hatched ground; ground datum placed left so labels never collide; views centred at exact 1:100 | spec + render (`0061d77`) |
| M22 DXF | mm dimension chains with ticks + type marks on `A-ANNO-IDEN`; ezdxf 0 errors; group-code parity spec vs PDF schedules | `fd88761` |
| G11 legend | Site sheet | render |
| G12 review boxes | Architect/Engineer boxes, always "Not reviewed", unsigned | spec |
| G13 view titles | Underlined title, scale, gross area | spec + render |

Not yet closed: G8 voids, G14 embedded fonts (viewers using a
substitute font may drop "²"; the text layer is correct), G15 A1 composite, G16 server-side package (M23), G17 location map, G18 parking/access.
SVG export still uses the screen dimension set (metres) and has no type marks; DXF uses TEXT+LINE dimensions, not DIMENSION entities. Elevation wall faces still show box joints from the per-segment model.
