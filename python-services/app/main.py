from app.geometry.land.routes import router as land_geometry_router
from app.plans.generation.routes import router as plans_generation_router
from fastapi import FastAPI

app = FastAPI(title="BuildMind Python Services", version="0.1.0")

app.include_router(land_geometry_router)
app.include_router(plans_generation_router)

@app.get("/health")
def health() -> dict[str, str]:
    return {"service": "buildmind-python", "status": "ok"}
