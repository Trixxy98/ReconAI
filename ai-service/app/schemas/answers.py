from typing import Literal

from pydantic import BaseModel, Field

from app.schemas.retrieval import DocumentType, SourceOut


class PolicyQuestion(BaseModel):
    question: str = Field(min_length=3, max_length=1000)
    document_types: list[DocumentType] | None = Field(default=None, max_length=7)  # default: all types
    top_k: int = Field(default=8, ge=1, le=12)


class ClaimOut(BaseModel):
    statement: str
    source_ids: list[str]


class RejectedClaimOut(ClaimOut):
    reason: str


class PolicyAnswer(BaseModel):
    status: Literal["answered", "insufficient_evidence", "refused", "invalid_output", "no_evidence"]
    claims: list[ClaimOut]
    rejected_claims: list[RejectedClaimOut]  # removed by the checks; shown for transparency, never as the answer
    missing: str
    sources: list[SourceOut]  # every source the model was given, in context order
    provider: str
    model: str | None
    prompt_version: str
    embedding_model: str | None
    reranker: str | None
    input_tokens: int | None
    output_tokens: int | None
    latency_ms: int | None
    requires_human_review: Literal[True] = True
