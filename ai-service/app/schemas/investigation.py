"""Contract for /ai/v1/investigations/analyze (proposal §10), adapted: the backend sends the facts it has
computed; the organisation comes from the trusted header; there is no LLM confidence score."""

from typing import Literal
from uuid import UUID

from pydantic import BaseModel, ConfigDict, Field

from app.generation.investigation import Action, Assessment, CandidateIn, ExceptionIn, TransactionIn
from app.schemas.retrieval import SourceOut

DEFAULT_QUESTION = "Why is this bank transaction unmatched, and what does the evidence suggest?"


class AnalyzeRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")
    investigation_id: UUID
    question: str = Field(default=DEFAULT_QUESTION, min_length=3, max_length=1000)
    transaction: TransactionIn
    exception: ExceptionIn | None = None
    candidates: list[CandidateIn] = Field(default_factory=list, max_length=10)


class StatementOut(BaseModel):
    statement: str
    source_ids: list[str]


class CandidateAssessmentOut(StatementOut):
    record_id: str
    cashbook_transaction_id: UUID
    assessment: Assessment


class RemovedOut(StatementOut):
    part: str
    reason: str


class RecordOut(BaseModel):
    id: str
    kind: str
    text: str
    transaction_id: UUID | None


class AnalyzeResponse(BaseModel):
    investigation_id: UUID
    status: Literal["analysis_completed", "insufficient_evidence", "refused", "invalid_output"]
    summary: StatementOut | None
    findings: list[StatementOut]
    candidate_assessments: list[CandidateAssessmentOut]
    conflicts: list[StatementOut]
    limitations: list[str]
    suggested_action: Action
    action_reason: StatementOut | None
    removed: list[RemovedOut]  # statements the checks removed; shown for transparency, never as the analysis
    notes: list[str]
    records: list[RecordOut]
    sources: list[SourceOut]
    provider: str
    model: str | None
    prompt_version: str
    embedding_model: str | None
    reranker: str | None
    input_tokens: int | None
    output_tokens: int | None
    latency_ms: int | None
    # Always true: the AI never confirms matches or posts adjustments.
    requires_human_approval: Literal[True] = True
