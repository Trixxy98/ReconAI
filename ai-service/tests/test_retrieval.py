import os
import uuid

import pytest
from fastapi.testclient import TestClient

from app.main import create_app
from app.retrieval import search as retrieval
from app.retrieval.search import Hit, bm25, deduplicate, rrf

KEY = "test-internal-key-0123456789abcdef"


# --- pure functions ---------------------------------------------------------------------------------------


def test_bm25_rewards_rare_terms_and_saturates_term_frequency():
    common = bm25(tf=1, df=900, n=1000, dl=50, avgdl=50)
    rare = bm25(tf=1, df=2, n=1000, dl=50, avgdl=50)
    assert rare > 5 * common
    assert bm25(10, 2, 1000, 50, 50) < 3 * bm25(1, 2, 1000, 50, 50)  # 10x the occurrences, not 10x the score
    assert bm25(1, 2, 1000, 200, 50) < bm25(1, 2, 1000, 50, 50)  # long chunks are normalised


def test_rrf_rewards_agreement_between_methods():
    a, b, c = (uuid.UUID(int=i) for i in (1, 2, 3))
    dense = [Hit(a, dense_rank=1), Hit(b, dense_rank=2)]
    keyword = [Hit(b, keyword_rank=1, matched_terms=["inv202612522"]), Hit(c, keyword_rank=2)]
    fused = rrf(dense, keyword)
    assert [h.chunk_id for h in fused] == [b, a, c]  # b is found by both
    assert fused[0].matched_terms == ["inv202612522"]
    assert fused[0].dense_rank == 2 and fused[0].keyword_rank == 1


def test_rrf_ties_are_broken_by_evidence_not_by_id():
    a, b = uuid.UUID(int=1), uuid.UUID(int=2)
    dense = [Hit(a, dense_rank=1, dense_similarity=0.7), Hit(b, dense_rank=2, dense_similarity=0.6)]
    keyword = [Hit(b, keyword_rank=1, keyword_score=9.0), Hit(a, keyword_rank=2, keyword_score=3.0)]
    fused = rrf(dense, keyword)
    assert fused[0].score == fused[1].score
    assert [h.chunk_id for h in fused] == [b, a]  # b has the stronger exact-term match


def doc_hit(i, doc, text):
    return Hit(uuid.UUID(int=i), document_id=uuid.UUID(int=100 + doc), text=text)


def test_near_duplicate_passages_are_dropped():
    page = "Bank service charges below RM50 are recorded monthly as a cashbook adjustment. The finance officer prepares it"
    hits = [doc_hit(1, 1, page + " (Page 1)"), doc_hit(2, 1, page + " (Page 2)"), doc_hit(3, 2, "Interest is recorded on the statement date.")]
    assert [h.chunk_id.int for h in deduplicate(hits)] == [1, 3]


def test_one_document_cannot_crowd_out_the_rest():
    hits = [doc_hit(i, 1, f"distinct passage number {i} about topic {i * 7}") for i in range(1, 6)] + [doc_hit(9, 2, "other evidence")]
    assert [h.chunk_id.int for h in deduplicate(hits, max_per_document=3)] == [1, 2, 3, 9]


def test_reranker_reorders_the_candidate_pool(monkeypatch):
    hits = [doc_hit(i, i, f"passage {i}") for i in (1, 2, 3)]

    class FakeCursor:
        def __enter__(self):
            return self

        def __exit__(self, *a):
            return False

    class FakeConn:
        def transaction(self):
            return FakeCursor()

        def cursor(self):
            return FakeCursor()

    monkeypatch.setattr(retrieval, "keyword", lambda *a: hits)
    monkeypatch.setattr(retrieval, "_attach_details", lambda *a: None)
    scores = {"passage 1": 0.1, "passage 2": 0.9, "passage 3": 0.5}
    out = retrieval.search(FakeConn(), uuid.uuid4(), "q", None, "keyword", 3,
                           reranker=lambda q, ps: [scores[p] for p in ps], rerank_candidates=2)
    # Only the first two candidates are reranked; the third keeps its place after them.
    assert [h.chunk_id.int for h in out] == [2, 1, 3]
    assert out[0].rerank_score == 0.9 and out[2].rerank_score is None


# --- endpoint (no database) --------------------------------------------------------------------------------


@pytest.fixture
def client(monkeypatch):
    calls = []

    def fake_search(conn, org, query, vector, mode, top_k, types, reranker=None, rerank_candidates=20):
        calls.append((org, query, vector is not None, mode, top_k, types))
        return []

    monkeypatch.setattr(retrieval, "search", fake_search)
    app = create_app()
    from app.api import routes

    app.dependency_overrides[routes.database] = lambda: None
    with TestClient(app) as c:
        yield c, calls


def post(c, body, org=None):
    headers = {"X-Internal-Api-Key": KEY, "X-Organization-Id": org or str(uuid.uuid4())}
    return c.post("/ai/v1/retrieval/search", json=body, headers=headers)


def test_tenant_comes_from_the_trusted_header(client):
    c, calls = client
    org = str(uuid.uuid4())
    assert post(c, {"query": "bank charges", "mode": "keyword", "document_types": ["Policy"]}, org).status_code == 200
    assert calls == [(uuid.UUID(org), "bank charges", False, "keyword", 8, ["Policy"])]


def test_dense_and_hybrid_need_the_model(client):
    c, _ = client
    assert post(c, {"query": "bank charges"}).status_code == 503


@pytest.mark.parametrize("body", [{"query": ""}, {"query": "x", "top_k": 21}, {"query": "x", "document_types": ["Secret"]},
                                  {"query": "x", "mode": "magic"}])
def test_request_limits(client, body):
    c, _ = client
    assert post(c, body).status_code == 422


# --- against the dev database with the synthetic documents (RECONAI_DB_TESTS=1) ----------------------------

db = pytest.mark.skipif(os.environ.get("RECONAI_DB_TESTS") != "1", reason="set RECONAI_DB_TESTS=1")


@pytest.fixture(scope="module")
def conn():
    import psycopg

    url = os.environ.get("SMOKE_DATABASE_URL") or f"postgresql://reconai:{os.environ['POSTGRES_PASSWORD']}@localhost:5432/reconai"
    with psycopg.connect(url) as c:
        yield c


def org(conn, email):
    return conn.execute("SELECT organization_id FROM users WHERE email = %s", (email,)).fetchone()[0]


@db
def test_identifiers_are_found_by_keyword_search(conn):
    hits = retrieval.search(conn, org(conn, "admin@demo.test"), "INV-2026-12522", None, "keyword", 3)
    assert hits[0].file_name == "RA-INV-2026-12522.txt"
    assert "inv202612522" in hits[0].matched_terms


@db
def test_amount_with_thousands_separator_is_found(conn):
    hits = retrieval.search(conn, org(conn, "admin@demo.test"), "transfer of RM1,700.00", None, "keyword", 3)
    assert "1700.00" in hits[0].matched_terms


@db
def test_query_terms_match_the_index_tokenisation_and_drop_stopwords(conn):
    with conn.cursor() as cur:
        terms = retrieval.query_terms(cur, "How much did Orkid pay for INV-2026-12522?")
    assert "inv202612522" in terms and "orkid" in terms
    assert not {"how", "did", "for"} & set(terms)


@db
def test_keyword_search_never_crosses_tenants(conn):
    demo, other = org(conn, "admin@demo.test"), org(conn, "admin@other.test")
    canary, file = "violet-harbour-7731 canary confidential", "other-org-confidential-bank-charges.md"
    assert all(h.file_name != file for h in retrieval.search(conn, demo, canary, None, "keyword", 20))
    assert retrieval.search(conn, other, canary, None, "keyword", 1)[0].file_name == file


@db
def test_document_type_filter(conn):
    hits = retrieval.search(conn, org(conn, "admin@demo.test"), "bank charges", None, "keyword", 10, ["HistoricalCase"])
    assert hits and {h.document_type for h in hits} == {"HistoricalCase"}
