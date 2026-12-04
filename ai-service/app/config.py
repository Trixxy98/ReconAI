from functools import lru_cache

from pydantic import Field, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(env_prefix="AI_", env_file=".env", extra="ignore")

    environment: str = "Development"
    # Shared secret between ASP.NET Core and this service. Only the backend may call /ai/v1.
    internal_api_key: SecretStr = Field(min_length=24)
    database_url: str = "postgresql://reconai:reconai_dev_password@localhost:5432/reconai"
    embedding_dimensions: int = 1536


@lru_cache
def get_settings() -> Settings:
    return Settings()  # type: ignore[call-arg]
