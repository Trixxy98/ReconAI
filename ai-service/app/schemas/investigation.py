"""Contract for /ai/v1/investigations/analyze (proposal section 10). Strictly validated output."""

from typing import Literal
from uuid import UUID

from pydantic import BaseModel, ConfigDict, Field


class Strict(BaseModel):
    model_config = ConfigDict(extra="forbid")


class AnalyzeRequest(Strict):
    investigation_id: UUID
    bank_transaction_id: UUID
    question: str = Field(min_length=1, max_length=2000)


class EvidenceItem(Strict):
    document_id: UUID
    chunk_id: UUID
    document_name: str
    page_number: int | None = None
    relevance: float = Field(ge=0, le=1, description="Retrieval relevance, not recommendation reliability.")


class Analysis(Strict):
    summary: str
    reason: str
    recommendation: str
    conflicts: list[str] = []
    limitations: list[str] = []
    confidence: float | None = Field(default=None, ge=0, le=1)


class AnalyzeResponse(Strict):
    investigation_id: UUID
    status: Literal["analysis_completed", "insufficient_evidence"]
    analysis: Analysis
    evidence: list[EvidenceItem]
    model_version: str
    # Always true: the AI never confirms matches or posts adjustments.
    requires_human_approval: Literal[True] = True
