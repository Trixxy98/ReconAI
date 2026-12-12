from functools import lru_cache

from pydantic import Field, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(env_prefix="AI_", env_file=".env", extra="ignore")

    environment: str = "Development"
    # Shared secret between ASP.NET Core and this service. Only the backend may call /ai/v1.
    internal_api_key: SecretStr = Field(min_length=24)
    database_url: str = "postgresql://reconai:reconai_dev_password@localhost:5432/reconai"
    embedding_dimensions: int = 1024  # bge-m3; must match document_chunks.embedding vector(1024)
    # Local bge-m3 (ONNX). Files are downloaded once from a pinned revision and verified by hash.
    embedding_enabled: bool = True
    embedding_model_dir: str = ".models"
    embedding_allow_download: bool = True
    embedding_max_tokens: int = 1024  # chunks are ~350 tokens; longer input is cut and reported
    embedding_batch_size: int = 16
    embedding_threads: int = 0  # 0 = onnxruntime default (all cores)


@lru_cache
def get_settings() -> Settings:
    return Settings()  # type: ignore[call-arg]
