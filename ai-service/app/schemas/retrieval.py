from typing import Literal
from uuid import UUID

from pydantic import BaseModel, Field

DocumentType = Literal["Policy", "Receipt", "RemittanceAdvice", "Invoice", "BankStatement", "HistoricalCase", "Other"]


class SearchRequest(BaseModel):
    query: str = Field(min_length=1, max_length=1000)
    top_k: int = Field(default=8, ge=1, le=20)
    mode: Literal["hybrid", "dense", "keyword"] = "hybrid"
    document_types: list[DocumentType] | None = Field(default=None, max_length=7)
    rerank: bool = True  # cross-encoder over the top candidates; skipped if the reranker is disabled


class SearchHitOut(BaseModel):
    chunk_id: UUID
    document_id: UUID
    file_name: str
    document_type: str
    chunk_index: int
    page_number: int | None
    section_title: str | None
    text: str
    score: float
    dense_rank: int | None
    dense_similarity: float | None
    keyword_rank: int | None
    keyword_score: float | None
    matched_terms: list[str]
    rerank_score: float | None


class SearchResponse(BaseModel):
    mode: str
    embedding_model: str | None
    reranker: str | None  # model that ordered the results, or null when not reranked
    results: list[SearchHitOut]


class ContextRequest(SearchRequest):
    max_chars: int = Field(default=12_000, ge=1_000, le=40_000)


class SourceOut(BaseModel):
    id: str  # S1, S2, ... the only ids an answer may cite
    chunk_id: UUID
    document_id: UUID
    file_name: str
    document_type: str
    page_number: int | None
    section_title: str | None
    text: str
    relevance: float | None
    truncated: bool
    citation: str


class ContextResponse(BaseModel):
    embedding_model: str | None
    reranker: str | None
    context: str
    omitted: int
    sources: list[SourceOut]
