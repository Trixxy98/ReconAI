"""Read access to the document tables. The backend owns every write; this service only searches."""

from __future__ import annotations

from psycopg_pool import ConnectionPool


def create_pool(database_url: str) -> ConnectionPool:
    # open=False: the service starts even if PostgreSQL is not up yet; connections open on first use.
    return ConnectionPool(database_url, min_size=0, max_size=4, open=False,
                          kwargs={"options": "-c default_transaction_read_only=on"})
