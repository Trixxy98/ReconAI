import logging
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

from fastapi import FastAPI

from app.api.routes import router
from app.config import get_settings
from app.db import create_pool
from app.embeddings.embedder import DIMENSIONS, EmbeddingRuntime
from app.generation.providers import create_provider
from app.reranking.runtime import RerankerRuntime

logging.basicConfig(level=logging.INFO)


def create_app() -> FastAPI:
    settings = get_settings()  # fail fast on missing configuration
    if settings.embedding_dimensions != DIMENSIONS:
        raise ValueError(f"AI_EMBEDDING_DIMENSIONS must be {DIMENSIONS} for bge-m3.")

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncIterator[None]:
        app.state.db.open(wait=False)  # connects in the background; search fails cleanly until the DB is up
        if settings.embedding_enabled:
            app.state.embeddings.start(
                settings.embedding_model_dir, settings.embedding_allow_download, settings.embedding_max_tokens,
                settings.embedding_batch_size, settings.embedding_threads,
            )
        if settings.reranker_enabled:
            app.state.reranker.start(settings.embedding_model_dir, settings.embedding_allow_download,
                                     settings.reranker_variant, settings.embedding_threads)
        yield
        app.state.db.close()

    app = FastAPI(
        lifespan=lifespan,
        title="ReconAI AI Service",
        version="0.1.0",
        docs_url="/docs" if settings.environment == "Development" else None,
        redoc_url=None,
    )
    app.state.embeddings = EmbeddingRuntime()
    app.state.reranker = RerankerRuntime()
    app.state.db = create_pool(settings.database_url)
    app.state.llm = create_provider(settings)
    app.include_router(router)

    @app.get("/health")
    def health() -> dict[str, str]:
        return {"status": "ok"}

    return app


app = create_app()
