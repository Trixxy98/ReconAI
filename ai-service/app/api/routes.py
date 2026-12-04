from fastapi import APIRouter, Depends, HTTPException, status

from app.schemas.investigation import AnalyzeRequest, AnalyzeResponse
from app.security import TenantId, require_internal_caller

router = APIRouter(prefix="/ai/v1", dependencies=[Depends(require_internal_caller)])

NOT_YET = "Planned for a later roadmap week"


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
