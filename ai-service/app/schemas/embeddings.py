from pydantic import BaseModel, Field

MAX_TEXTS = 64
MAX_TEXT_CHARS = 8000


class EmbedRequest(BaseModel):
    texts: list[str] = Field(min_length=1, max_length=MAX_TEXTS)


class EmbedResponse(BaseModel):
    model: str
    dimensions: int
    embeddings: list[list[float]]
    truncated: list[int]  # indexes of texts cut at the model's token limit


class EmbeddingStatus(BaseModel):
    state: str
    model: str
    dimensions: int
    error: str | None = None
    reranker_state: str = "disabled"
    reranker_model: str | None = None
    reranker_error: str | None = None
    llm_provider: str = "disabled"
    llm_model: str | None = None
