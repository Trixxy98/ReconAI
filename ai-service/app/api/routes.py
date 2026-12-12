from typing import Annotated

from fastapi import APIRouter, Depends, HTTPException, Query, Request, status

from app.chunking.chunker import CHUNKER_VERSION, chunk
from app.embeddings.embedder import DIMENSIONS, EmbeddingRuntime
from app.embeddings.model_files import MODEL_ID
from app.extraction.extractor import ExtractionError, extract
from app.schemas.documents import ChunkOut, ExtractResponse
from app.schemas.embeddings import MAX_TEXT_CHARS, EmbeddingStatus, EmbedRequest, EmbedResponse
from app.schemas.investigation import AnalyzeRequest, AnalyzeResponse
from app.security import TenantId, require_internal_caller

MAX_DOCUMENT_BYTES = 20 * 1024 * 1024

router = APIRouter(prefix="/ai/v1", dependencies=[Depends(require_internal_caller)])

NOT_YET = "Planned for a later roadmap week"


@router.post("/documents/extract", response_model=ExtractResponse)
async def extract_document(
    request: Request, tenant: TenantId, file_name: Annotated[str, Query(min_length=1, max_length=260)]
) -> ExtractResponse:
    """Extract and chunk a file sent as the raw request body. Stores nothing (the ingest step does, day 4)."""
    declared = int(request.headers.get("content-length") or 0)
    if declared > MAX_DOCUMENT_BYTES:
        raise HTTPException(status.HTTP_413_CONTENT_TOO_LARGE, "Document larger than 20 MB")
    body = bytearray()
    async for part in request.stream():
        body.extend(part)
        if len(body) > MAX_DOCUMENT_BYTES:
            raise HTTPException(status.HTTP_413_CONTENT_TOO_LARGE, "Document larger than 20 MB")
    try:
        doc = extract(bytes(body), file_name)
    except ExtractionError as e:
        raise HTTPException(status.HTTP_422_UNPROCESSABLE_CONTENT, str(e)) from e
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


@router.get("/embeddings/status", response_model=EmbeddingStatus)
def embedding_status(runtime: Embeddings) -> EmbeddingStatus:
    return EmbeddingStatus(state=runtime.state, model=MODEL_ID, dimensions=DIMENSIONS, error=runtime.error)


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


@router.post("/documents/ingest")
def ingest_document(tenant: TenantId) -> None:  # Week 4
    raise HTTPException(status.HTTP_501_NOT_IMPLEMENTED, NOT_YET)


@router.post("/retrieval/search")
def search(tenant: TenantId) -> None:  # Week 5
    raise HTTPException(status.HTTP_501_NOT_IMPLEMENTED, NOT_YET)


@router.post("/investigations/analyze", response_model=AnalyzeResponse)
def analyze(req: AnalyzeRequest, tenant: TenantId) -> AnalyzeResponse:  # Week 6
    raise HTTPException(status.HTTP_501_NOT_IMPLEMENTED, NOT_YET)


@router.get("/whoami")
def whoami(tenant: TenantId) -> dict[str, str]:
    """Wiring check: confirms the backend -> AI service auth and tenant header work."""
    return {"organization_id": str(tenant)}
