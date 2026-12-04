import uuid

import pytest
from fastapi.testclient import TestClient
from pydantic import ValidationError

from app.main import create_app
from app.schemas.investigation import AnalyzeResponse

KEY = "test-internal-key-0123456789abcdef"
client = TestClient(create_app())


def headers(key: str | None = KEY, org: str | None = None) -> dict[str, str]:
    h = {"X-Organization-Id": org or str(uuid.uuid4())}
    if key:
        h["X-Internal-Api-Key"] = key
    return h


def test_health_is_public():
    assert client.get("/health").json() == {"status": "ok"}


@pytest.mark.parametrize("key", [None, "wrong-key"])
def test_internal_routes_reject_unauthenticated_callers(key):
    assert client.get("/ai/v1/whoami", headers=headers(key)).status_code == 401


def test_tenant_header_is_required():
    r = client.get("/ai/v1/whoami", headers={"X-Internal-Api-Key": KEY})
    assert r.status_code == 422


def test_whoami_echoes_trusted_tenant():
    org = str(uuid.uuid4())
    assert client.get("/ai/v1/whoami", headers=headers(org=org)).json() == {"organization_id": org}


def test_analysis_response_must_require_human_approval():
    payload = {
        "investigation_id": str(uuid.uuid4()),
        "status": "analysis_completed",
        "analysis": {"summary": "s", "reason": "r", "recommendation": "x"},
        "evidence": [],
        "model_version": "test",
        "requires_human_approval": False,
    }
    with pytest.raises(ValidationError):
        AnalyzeResponse.model_validate(payload)
