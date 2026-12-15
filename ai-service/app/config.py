from functools import lru_cache
from typing import Literal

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
    # Local cross-encoder reranker (bge-reranker-v2-m3). int8 scores within 0.04 of fp32 and is ~6x faster
    # (scripts/reranker_parity.py); files live next to the embedding model.
    reranker_enabled: bool = True
    reranker_variant: Literal["int8", "fp32"] = "int8"
    reranker_candidates: int = 20
    # LLM for explanations only (never matching or numbers). "claude" sends the question and the retrieved
    # evidence to the Anthropic API; "ollama" keeps everything on a local Ollama server.
    llm_provider: Literal["claude", "ollama", "disabled"] = "claude"
    llm_model: str | None = None  # default: claude-opus-5-5 or qwen3:4b
    llm_effort: Literal["low", "medium", "high"] = "medium"  # Claude only
    llm_timeout_seconds: float = 120
    ollama_url: str = "http://localhost:11434"
    # Read from the standard variable name; the SDK's own credential chain is used when unset.
    anthropic_api_key: SecretStr | None = Field(default=None, validation_alias="ANTHROPIC_API_KEY")


@lru_cache
def get_settings() -> Settings:
    return Settings()  # type: ignore[call-arg]
