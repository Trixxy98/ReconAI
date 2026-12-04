import hmac
from typing import Annotated
from uuid import UUID

from fastapi import Depends, Header, HTTPException, status

from app.config import Settings, get_settings


def require_internal_caller(
    settings: Annotated[Settings, Depends(get_settings)],
    x_internal_api_key: Annotated[str | None, Header()] = None,
) -> None:
    """Reject anything that is not the ASP.NET Core backend."""
    expected = settings.internal_api_key.get_secret_value()
    if not x_internal_api_key or not hmac.compare_digest(x_internal_api_key, expected):
        raise HTTPException(status.HTTP_401_UNAUTHORIZED, "Invalid internal credentials")


def tenant_scope(x_organization_id: Annotated[UUID, Header()]) -> UUID:
    """Organization scope set by the trusted backend from the user's JWT, never by the browser.

    Every retrieval query must filter on this value *before* ranking (proposal section 14).
    """
    return x_organization_id


TenantId = Annotated[UUID, Depends(tenant_scope)]
