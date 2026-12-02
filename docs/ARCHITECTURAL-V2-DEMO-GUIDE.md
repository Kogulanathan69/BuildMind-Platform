# Architectural V2 — demonstration guide

Backend on WSL (127.0.0.1:5282) with the rebuilt python-services, frontend at http://localhost:4300.
Use a disposable test account and project.

| # | Step | What to show |
| --- | --- | --- |
| 1 | Sign in → **New project** (New Home Construction) | Lands on *Locate your property* |
| 2 | Locate (Mapbox) → boundary (e.g. *Enter measurements* 20 × 30) → validate → **Confirm land** | Land confirmed card |
| 3 | Requirements: 2 bedrooms, living, kitchen, 2 bathrooms (or 2 floors) → save | New requirements revision |
| 4 | **Generate layout alternatives** | Real job status; three alternatives with algorithm `bm-architectural-engine/2` |
| 5 | Each alternative | CAD-style drawing: solid walls, door swings, windows, furniture, stairs, dimension chains, scale bar; area schedule (gross, rooms, corridors, walls) |
| 6 | Floors (2-storey) | *Ground floor / First floor* switch; stair in the same place; upper floor within the ground floor |
| 7 | **Compare** | Side-by-side compact drawings and metrics |
| 8 | **Select this layout** → plan editor | Move a room with *adjust neighbouring rooms*; preview → save; invalid moves are refused |
| 9 | Confirm final plan | Existing confirmation workflow |
| 10 | **Drawing sheets (PDF, A3)** | Site plan (parcel), one plan per floor at 1:100 at A3, schedules incl. door/window marks, status *Preliminary concept — not for construction*, regulatory evidence *NOT ESTABLISHED* |
| 11 | **CAD file (DXF)** | Opens in any DXF viewer, metres, layers A-WALL-EXTR / A-WALL-INTR / A-DOOR / A-GLAZ / A-FURN / A-ANNO-* |
| 12 | Reports page | Existing evidence report (unchanged) |

Talking points: the old engine produced 44.25 m² of rooms inside a 279 m² wall envelope and three
translated copies; the new engine has 0 m² unassigned space, an explicit hallway, door-graph-validated
access and topologically different alternatives. Regulatory compliance is not established (synthetic
setbacks only); STEP 8B/G06 and Google Maps remain on hold.

Fallback if the backend is unavailable: `npm run build:mock` and serve `dist/` — clearly say *demo data*
(the banner says so); the mock serves concepts produced offline by the same engine.

Next slices (not implemented): elevations/sections/roof/3D massing from the same model; road-edge-aware
entrance; versioned contract 0.2-draft; .NET requirements propagation; server-side PDF.
