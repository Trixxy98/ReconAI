import logging
from collections.abc import Iterator
from typing import Annotated

import psycopg
from fastapi import APIRouter, Depends, HTTPException, Query, Request, status
from fastapi.concurrency import run_in_threadpool

from app.chunking.chunker import CHUNKER_VERSION, chunk
from app.config import Settings, get_settings
from app.embeddings.embedder import DIMENSIONS, EmbeddingRuntime
from app.embeddings.model_files import MODEL_ID
from app.extraction.extractor import ExtractedDocument, ExtractionError, extract
from app.generation import investigation as inv
from app.generation.answer import PROMPT_VERSION
from app.generation.answer import answer as grounded_answer
from app.generation.providers import LlmProvider, LlmUnavailable
from app.reranking.runtime import RerankerRuntime
from app.retrieval import search as retrieval
from app.retrieval.context import assemble
from app.schemas.answers import ClaimOut, PolicyAnswer, PolicyQuestion, RejectedClaimOut
from app.schemas.documents import ChunkOut, ExtractResponse, IngestChunk, IngestResponse
from app.schemas.embeddings import MAX_TEXT_CHARS, EmbeddingStatus, EmbedRequest, EmbedResponse
from app.schemas.investigation import (
    AnalyzeRequest,
    AnalyzeResponse,
    CandidateAssessmentOut,
    RecordOut,
    RemovedOut,
    StatementOut,
)
from app.schemas.retrieval import (
    ContextRequest,
    ContextResponse,
    SearchHitOut,
    SearchRequest,
    SearchResponse,
    SourceOut,
)
from app.security import TenantId, require_internal_caller

MAX_DOCUMENT_BYTES = 20 * 1024 * 1024
log = logging.getLogger(__name__)

router = APIRouter(prefix="/ai/v1", dependencies=[Depends(require_internal_caller)])

NOT_YET = "Planned for a later roadmap week"
INVESTIGATION_HITS_PER_QUERY = 4  # policies/cases, then supporting documents
INVESTIGATION_CONTEXT_CHARS = 9_000  # records take the rest of the prompt


FileName = Annotated[str, Query(min_length=1, max_length=260)]


async def read_document(request: Request) -> bytes:
    declared = int(request.headers.get("content-length") or 0)
    if declared > MAX_DOCUMENT_BYTES:
        raise HTTPException(status.HTTP_413_CONTENT_TOO_LARGE, "Document larger than 20 MB")
    body = bytearray()
    async for part in request.stream():
        body.extend(part)
        if len(body) > MAX_DOCUMENT_BYTES:
            raise HTTPException(status.HTTP_413_CONTENT_TOO_LARGE, "Document larger than 20 MB")
    return bytes(body)


def extract_or_422(data: bytes, file_name: str) -> ExtractedDocument:
    try:
        return extract(data, file_name)
    except ExtractionError as e:
        raise HTTPException(status.HTTP_422_UNPROCESSABLE_CONTENT, str(e)) from e


@router.post("/documents/extract", response_model=ExtractResponse)
async def extract_document(request: Request, tenant: TenantId, file_name: FileName) -> ExtractResponse:
    """Extract and chunk a file sent as the raw request body, for previews. Stores nothing."""
    doc = await run_in_threadpool(extract_or_422, await read_document(request), file_name)
    chunks = chunk(doc)
    return ExtractResponse(
        file_name=file_name,
        page_count=doc.page_count,
        block_count=len(doc.blocks),
        char_count=doc.char_count,
        warnings=doc.warnings,
        chunker_version=CHUNKER_VERSION,
        chunks=[ChunkOut(index=c.index, text=c.text, section_title=c.section_title, page_number=c.page_number,
                         page_end=c.page_end, char_count=c.char_count) for c in chunks],
    )


def embedding_runtime(request: Request) -> EmbeddingRuntime:
    return request.app.state.embeddings


Embeddings = Annotated[EmbeddingRuntime, Depends(embedding_runtime)]


def reranker_runtime(request: Request) -> RerankerRuntime:
    return request.app.state.reranker


Reranker = Annotated[RerankerRuntime, Depends(reranker_runtime)]


def llm_provider(request: Request) -> LlmProvider:
    provider: LlmProvider | None = request.app.state.llm
    if provider is None:
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, "No LLM is configured (AI_LLM_PROVIDER=disabled).")
    return provider


Llm = Annotated[LlmProvider, Depends(llm_provider)]


@router.get("/embeddings/status", response_model=EmbeddingStatus)
def embedding_status(runtime: Embeddings, rerank: Reranker, request: Request) -> EmbeddingStatus:
    return EmbeddingStatus(state=runtime.state, model=MODEL_ID, dimensions=DIMENSIONS, error=runtime.error,
                           reranker_state=rerank.state,
                           reranker_model=rerank.reranker.model_id if rerank.reranker else None,
                           reranker_error=rerank.error,
                           llm_provider=request.app.state.llm.name if request.app.state.llm else "disabled",
                           llm_model=request.app.state.llm.model if request.app.state.llm else None)


@router.post("/embeddings", response_model=EmbedResponse)
def embed(req: EmbedRequest, runtime: Embeddings) -> EmbedResponse:
    """Embed document chunks or a search query (bge-m3 needs no query prefix). Stateless: stores nothing."""
    if any(not t.strip() or len(t) > MAX_TEXT_CHARS for t in req.texts):
        raise HTTPException(status.HTTP_422_UNPROCESSABLE_CONTENT, f"Each text must be 1-{MAX_TEXT_CHARS} characters.")
    if runtime.state != "ready" or runtime.embedder is None:
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Embedding model is {runtime.state}.",
                            headers={"Retry-After": "30"})
    vectors, truncated = runtime.embed(req.texts)
    return EmbedResponse(model=runtime.embedder.model_id, dimensions=DIMENSIONS,
                         embeddings=vectors.round(7).tolist(), truncated=truncated)


@router.post("/documents/ingest", response_model=IngestResponse)
async def ingest_document(
    request: Request, tenant: TenantId, file_name: FileName, runtime: Embeddings
) -> IngestResponse:
    """Extract, chunk and embed a file sent as the raw request body.

    Stateless: the backend stores the chunks and vectors, so all database writes stay in one place and
    under the backend's tenant checks. 503 (retry later) while the model loads; 422 for unreadable files.
    """
    if runtime.state != "ready" or runtime.embedder is None:
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Embedding model is {runtime.state}.",
                            headers={"Retry-After": "30"})
    doc = await run_in_threadpool(extract_or_422, await read_document(request), file_name)
    chunks = chunk(doc)
    vectors, truncated = await run_in_threadpool(runtime.embed, [c.text for c in chunks])
    cut = set(truncated)
    log.info("Ingested %s for %s: %d chunks", file_name, tenant, len(chunks))
    return IngestResponse(
        file_name=file_name,
        page_count=doc.page_count,
        char_count=doc.char_count,
        warnings=doc.warnings,
        chunker_version=CHUNKER_VERSION,
        embedding_model=runtime.embedder.model_id,
        dimensions=DIMENSIONS,
        chunks=[IngestChunk(index=c.index, text=c.text, section_title=c.section_title, page_number=c.page_number,
                            page_end=c.page_end, char_count=c.char_count, embedding=vectors[i].round(7).tolist(),
                            truncated=i in cut)
                for i, c in enumerate(chunks)],
    )


def database(request: Request) -> Iterator[psycopg.Connection]:
    with request.app.state.db.connection(timeout=10) as conn:
        yield conn


Db = Annotated[psycopg.Connection, Depends(database)]


@router.post("/retrieval/search", response_model=SearchResponse)
def search(req: SearchRequest, tenant: TenantId, runtime: Embeddings, rerank: Reranker, conn: Db,
           settings: Annotated[Settings, Depends(get_settings)]) -> SearchResponse:
    """Hybrid (default), dense or keyword search in the caller's organisation only."""
    hits, embedding_model, reranker_model = run_search(req, tenant, runtime, rerank, conn, settings)
    return SearchResponse(mode=req.mode, embedding_model=embedding_model, reranker=reranker_model,
                          results=[SearchHitOut(**h.__dict__) for h in hits])


@router.post("/retrieval/context", response_model=ContextResponse)
def context(req: ContextRequest, tenant: TenantId, runtime: Embeddings, rerank: Reranker, conn: Db,
            settings: Annotated[Settings, Depends(get_settings)]) -> ContextResponse:
    """Search, then assemble the bounded evidence context that an LLM would receive, with source ids."""
    hits, embedding_model, reranker_model = run_search(req, tenant, runtime, rerank, conn, settings)
    ctx = assemble(hits, req.max_chars)
    return ContextResponse(
        embedding_model=embedding_model, reranker=reranker_model, context=ctx.text, omitted=ctx.omitted,
        sources=[SourceOut(**s.__dict__, citation=s.citation()) for s in ctx.sources],
    )


def run_search(req: SearchRequest, tenant, runtime: EmbeddingRuntime, rerank: RerankerRuntime, conn,
               settings: Settings) -> tuple[list, str | None, str | None]:
    vector = None
    if req.mode != "keyword":
        if runtime.state != "ready" or runtime.embedder is None:
            raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Embedding model is {runtime.state}.",
                                headers={"Retry-After": "30"})
        vector = runtime.embed([req.query])[0][0].tolist()
    scorer = None
    if req.rerank and rerank.state != "disabled":
        if rerank.state != "ready" or rerank.reranker is None:
            raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Reranker is {rerank.state}.",
                                headers={"Retry-After": "30"})
        scorer = rerank.score
    hits = retrieval.search(conn, tenant, req.query, vector, req.mode, req.top_k, req.document_types,
                            reranker=scorer, rerank_candidates=settings.reranker_candidates)
    return (hits,
            runtime.embedder.model_id if vector is not None and runtime.embedder else None,
            rerank.reranker.model_id if scorer and rerank.reranker else None)


@router.post("/answers/policy", response_model=PolicyAnswer)
def policy_answer(req: PolicyQuestion, tenant: TenantId, runtime: Embeddings, rerank: Reranker, conn: Db, llm: Llm,
                  settings: Annotated[Settings, Depends(get_settings)]) -> PolicyAnswer:
    """Answer a question from this organisation's documents, with checked citations. Explains only."""
    search_req = SearchRequest(query=req.question, top_k=req.top_k, document_types=req.document_types)
    hits, embedding_model, reranker_model = run_search(search_req, tenant, runtime, rerank, conn, settings)
    ctx = assemble(hits)
    try:
        result = grounded_answer(req.question, ctx, llm)
    except LlmUnavailable as e:
        log.warning("LLM unavailable: %s", e)
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, str(e), headers={"Retry-After": "30"}) from e
    log.info("policy answer: status=%s claims=%d rejected=%d model=%s tokens=%s/%s %sms", result.status,
             len(result.claims), len(result.rejected), result.model, result.input_tokens, result.output_tokens,
             result.latency_ms)
    return PolicyAnswer(
        status=result.status,
        claims=[ClaimOut(statement=c.statement, source_ids=c.source_ids) for c in result.claims],
        rejected_claims=[RejectedClaimOut(statement=c.statement, source_ids=c.source_ids, reason=c.reason)
                         for c in result.rejected],
        missing=result.missing,
        sources=[SourceOut(**s.__dict__, citation=s.citation()) for s in ctx.sources],
        provider=llm.name, model=result.model, prompt_version=PROMPT_VERSION,
        embedding_model=embedding_model, reranker=reranker_model,
        input_tokens=result.input_tokens, output_tokens=result.output_tokens, latency_ms=result.latency_ms,
    )


@router.post("/investigations/analyze", response_model=AnalyzeResponse)
def analyze_investigation(req: AnalyzeRequest, tenant: TenantId, runtime: Embeddings, rerank: Reranker, conn: Db,
                          llm: Llm, settings: Annotated[Settings, Depends(get_settings)]) -> AnalyzeResponse:
    """Explain an unmatched bank transaction from backend facts plus retrieved evidence. Explains only."""
    if runtime.state != "ready" or runtime.embedder is None:
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Embedding model is {runtime.state}.",
                            headers={"Retry-After": "30"})
    if rerank.state not in ("ready", "disabled"):
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, f"Reranker is {rerank.state}.",
                            headers={"Retry-After": "30"})
    scorer = rerank.score if rerank.state == "ready" else None

    records = inv.build_records(req.transaction, req.exception, req.candidates)
    queries = inv.retrieval_queries(req.transaction, req.exception, req.candidates)
    vectors, _ = runtime.embed([q for q, _ in queries])
    hits, seen = [], set()
    for (query, types), vector in zip(queries, vectors, strict=True):
        for h in retrieval.search(conn, tenant, query, vector.tolist(), "hybrid", INVESTIGATION_HITS_PER_QUERY, types,
                                  reranker=scorer, rerank_candidates=settings.reranker_candidates):
            if h.chunk_id not in seen:
                seen.add(h.chunk_id)
                hits.append(h)
    ctx = assemble(hits, INVESTIGATION_CONTEXT_CHARS)
    try:
        a = inv.analyze(req.question, records, ctx, llm)
    except LlmUnavailable as e:
        log.warning("LLM unavailable: %s", e)
        raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, str(e), headers={"Retry-After": "30"}) from e
    log.info("investigation %s: status=%s action=%s findings=%d removed=%d model=%s %sms", req.investigation_id,
             a.status, a.suggested_action, len(a.findings), len(a.removed), a.model, a.latency_ms)

    def out(s):
        return StatementOut(statement=s.statement, source_ids=s.source_ids) if s else None

    return AnalyzeResponse(
        investigation_id=req.investigation_id, status=a.status, summary=out(a.summary),
        findings=[out(s) for s in a.findings],
        candidate_assessments=[CandidateAssessmentOut(**c.__dict__) for c in a.candidate_assessments],
        conflicts=[out(s) for s in a.conflicts], limitations=a.limitations,
        suggested_action=a.suggested_action, action_reason=out(a.action_reason),
        removed=[RemovedOut(**r.__dict__) for r in a.removed], notes=a.notes,
        records=[RecordOut(**r.__dict__) for r in records],
        sources=[SourceOut(**s.__dict__, citation=s.citation()) for s in ctx.sources],
        provider=llm.name, model=a.model, prompt_version=inv.PROMPT_VERSION,
        embedding_model=runtime.embedder.model_id, reranker=rerank.reranker.model_id if scorer and rerank.reranker else None,
        input_tokens=a.input_tokens, output_tokens=a.output_tokens, latency_ms=a.latency_ms,
    )


@router.get("/whoami")
def whoami(tenant: TenantId) -> dict[str, str]:
    """Wiring check: confirms the backend -> AI service auth and tenant header work."""
    return {"organization_id": str(tenant)}
