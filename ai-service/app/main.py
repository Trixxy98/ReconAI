from fastapi import FastAPI

from app.api.routes import router
from app.config import get_settings


def create_app() -> FastAPI:
    settings = get_settings()  # fail fast on missing configuration
    app = FastAPI(
        title="ReconAI AI Service",
        version="0.1.0",
        docs_url="/docs" if settings.environment == "Development" else None,
        redoc_url=None,
    )
    app.include_router(router)

    @app.get("/health")
    def health() -> dict[str, str]:
        return {"status": "ok"}

    return app


app = create_app()
