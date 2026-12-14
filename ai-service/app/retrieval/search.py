"""Tenant-filtered hybrid retrieval over document chunks.

- **Dense**: bge-m3 cosine distance with pgvector's HNSW index. Iterative index scans keep going until
  enough rows pass the tenant filter, so a filtered search still returns k rows.
- **Keyword**: PostgreSQL full-text search (`simple` configuration: no stemming, so English, Malay and
  identifiers all work) scored with BM25. PostgreSQL's own `ts_rank` has no inverse document frequency,
  so common words would dominate; document frequencies come from the GIN index instead.
- **Hybrid**: reciprocal rank fusion (RRF) of both lists. It needs no score calibration between the two
  methods, which have unrelated scales.

The tenant filter is in every SQL statement's WHERE clause, so it applies *before* ranking (proposal
section 14). Only documents with status Ready are searched.
"""

from __future__ import annotations

import math
import re
from collections.abc import Callable, Sequence
from dataclasses import dataclass, field
from typing import Literal
from uuid import UUID

import psycopg

from app.retrieval.stopwords import STOPWORDS

Mode = Literal["hybrid", "dense", "keyword"]

CANDIDATES = 50  # per method, before fusion
RRF_K = 60  # standard constant from Cormack et al. (2009)
BM25_K1 = 1.2
BM25_B = 0.75
MAX_QUERY_TERMS = 32

_FILTER = """
    c.organization_id = %(org)s
    AND d.organization_id = %(org)s
    AND d.status = 'Ready'
    AND (%(types)s::text[] IS NULL OR d.document_type = ANY(%(types)s::text[]))
"""


@dataclass
class Hit:
    chunk_id: UUID
    document_id: UUID = None  # type: ignore[assignment]
    file_name: str = ""
    document_type: str = ""
    chunk_index: int = 0
    page_number: int | None = None
    section_title: str | None = None
    text: str = ""
    dense_rank: int | None = None
    dense_similarity: float | None = None
    keyword_rank: int | None = None
    keyword_score: float | None = None
    score: float = 0.0  # fused (hybrid) or the single method's score
    rerank_score: float | None = None  # cross-encoder relevance in [0, 1], when reranked
    matched_terms: list[str] = field(default_factory=list)


# --- dense ------------------------------------------------------------------------------------------------


def dense(cur: psycopg.Cursor, org: UUID, vector: list[float], types: list[str] | None, limit: int) -> list[Hit]:
    cur.execute("SET LOCAL hnsw.iterative_scan = relaxed_order")
    cur.execute("SET LOCAL hnsw.ef_search = 100")
    # relaxed_order may return rows slightly out of order; the outer query sorts them exactly.
    cur.execute(
        f"""
        WITH nearest AS MATERIALIZED (
            SELECT c.id, c.embedding <=> %(q)s::vector AS distance
            FROM document_chunks c JOIN documents d ON d.id = c.document_id
            WHERE {_FILTER} AND c.embedding IS NOT NULL
            ORDER BY c.embedding <=> %(q)s::vector
            LIMIT %(k)s)
        SELECT id, distance FROM nearest ORDER BY distance
        """,
        {"q": _vec(vector), "org": org, "types": types, "k": limit},
    )
    return [Hit(chunk_id=r[0], dense_rank=i, dense_similarity=1 - float(r[1]), score=1 - float(r[1]))
            for i, r in enumerate(cur.fetchall(), start=1)]


def _vec(v: list[float]) -> str:
    return "[" + ",".join(f"{x:.7f}" for x in v) + "]"


# --- keyword ----------------------------------------------------------------------------------------------


def query_terms(cur: psycopg.Cursor, query: str) -> list[str]:
    """Lexemes of the query, produced exactly as the index produces them, minus stopwords."""
    cur.execute(
        "SELECT lexeme FROM unnest(to_tsvector('simple', reconai_search_text(%s))) ORDER BY lexeme",
        (query,),
    )
    terms = [r[0] for r in cur.fetchall()]
    return [t for t in terms if t not in STOPWORDS and (len(t) > 1 or t.isdigit())][:MAX_QUERY_TERMS]


def bm25(tf: int, df: int, n: int, dl: float, avgdl: float) -> float:
    idf = math.log(1 + (n - df + 0.5) / (df + 0.5))
    return idf * tf * (BM25_K1 + 1) / (tf + BM25_K1 * (1 - BM25_B + BM25_B * dl / max(avgdl, 1e-9)))


def keyword(cur: psycopg.Cursor, org: UUID, query: str, types: list[str] | None, limit: int) -> list[Hit]:
    terms = query_terms(cur, query)
    if not terms:
        return []
    params = {"org": org, "types": types, "terms": terms}

    # Corpus statistics for this tenant (and type filter). dl = distinct lexemes per chunk.
    cur.execute(
        f"""SELECT count(*), coalesce(avg(length(c.search_vector)), 0)
            FROM document_chunks c JOIN documents d ON d.id = c.document_id WHERE {_FILTER}""",
        params,
    )
    n, avgdl = cur.fetchone()
    if n == 0:
        return []
    cur.execute(
        f"""SELECT t, (SELECT count(*) FROM document_chunks c JOIN documents d ON d.id = c.document_id
                       WHERE {_FILTER} AND c.search_vector @@ to_tsquery('simple', quote_literal(t)))
            FROM unnest(%(terms)s::text[]) AS t""",
        params,
    )
    df = dict(cur.fetchall())

    # Candidates contain at least one term; their term frequencies come from the stored tsvector.
    cur.execute(
        f"""
        WITH q AS (SELECT to_tsquery('simple', string_agg(quote_literal(t), ' | ')) AS tsq
                   FROM unnest(%(terms)s::text[]) AS t),
        cand AS (
            SELECT c.id, c.search_vector
            FROM document_chunks c JOIN documents d ON d.id = c.document_id, q
            WHERE {_FILTER} AND c.search_vector @@ q.tsq
            ORDER BY ts_rank_cd(c.search_vector, q.tsq) DESC
            LIMIT 1000)
        SELECT cand.id, length(cand.search_vector), u.lexeme, cardinality(u.positions)
        FROM cand, unnest(cand.search_vector) AS u
        WHERE u.lexeme = ANY(%(terms)s::text[])
        """,
        params,
    )
    scores: dict[UUID, float] = {}
    matched: dict[UUID, list[str]] = {}
    for chunk_id, dl, lexeme, tf in cur.fetchall():
        scores[chunk_id] = scores.get(chunk_id, 0.0) + bm25(tf, df.get(lexeme, 0), n, dl, float(avgdl))
        matched.setdefault(chunk_id, []).append(lexeme)

    ranked = sorted(scores.items(), key=lambda kv: (-kv[1], str(kv[0])))[:limit]
    return [Hit(chunk_id=cid, keyword_rank=i, keyword_score=s, score=s, matched_terms=sorted(matched[cid]))
            for i, (cid, s) in enumerate(ranked, start=1)]


# --- fusion -----------------------------------------------------------------------------------------------


def rrf(dense_hits: list[Hit], keyword_hits: list[Hit], k: int = RRF_K) -> list[Hit]:
    merged: dict[UUID, Hit] = {}
    for h in dense_hits:
        merged[h.chunk_id] = Hit(chunk_id=h.chunk_id, dense_rank=h.dense_rank, dense_similarity=h.dense_similarity)
    for h in keyword_hits:
        m = merged.setdefault(h.chunk_id, Hit(chunk_id=h.chunk_id))
        m.keyword_rank, m.keyword_score, m.matched_terms = h.keyword_rank, h.keyword_score, h.matched_terms
    for m in merged.values():
        m.score = sum(1 / (k + r) for r in (m.dense_rank, m.keyword_rank) if r is not None)
    # Equal RRF scores are common (ranks 1+2 vs 2+1). Break ties on exact-term evidence (BM25), then on
    # semantic similarity, and only last on the id, so the order never depends on an arbitrary uuid.
    return sorted(merged.values(), key=lambda h: (-h.score, -(h.keyword_score or 0.0),
                                                  -(h.dense_similarity or -1.0), str(h.chunk_id)))


# --- entry point ------------------------------------------------------------------------------------------


RERANK_CANDIDATES = 20
MAX_PER_DOCUMENT = 3
NEAR_DUPLICATE = 0.85  # Jaccard similarity of word 3-shingles

Scorer = Callable[[str, list[str]], Sequence[float]]


def search(
    conn: psycopg.Connection,
    org: UUID,
    query: str,
    query_vector: list[float] | None,
    mode: Mode = "hybrid",
    top_k: int = 8,
    types: list[str] | None = None,
    reranker: Scorer | None = None,
    rerank_candidates: int = RERANK_CANDIDATES,
) -> list[Hit]:
    """Retrieve, optionally rerank, remove near-duplicates and cap passages per document, then cut to top_k."""
    with conn.transaction(), conn.cursor() as cur:
        dense_hits = dense(cur, org, query_vector, types, CANDIDATES) if mode != "keyword" and query_vector else []
        keyword_hits = keyword(cur, org, query, types, CANDIDATES) if mode != "dense" else []
        hits = {"dense": dense_hits, "keyword": keyword_hits}.get(mode) or rrf(dense_hits, keyword_hits)
        # Headroom so that removing duplicates still leaves top_k results.
        hits = hits[:max(rerank_candidates if reranker else 0, top_k * 3)]
        _attach_details(cur, org, hits)

    if reranker and hits:
        pool = hits[:rerank_candidates]
        scores = reranker(query, [_passage(h) for h in pool])
        for h, sc in zip(pool, scores, strict=True):
            h.rerank_score = float(sc)
        # Reranked candidates first, in reranker order; anything beyond the pool keeps its retrieval order.
        hits = sorted(pool, key=lambda h: -(h.rerank_score or 0.0)) + hits[len(pool):]
    return deduplicate(hits)[:top_k]


def _passage(h: Hit) -> str:
    return f"{h.section_title}\n{h.text}" if h.section_title else h.text


def deduplicate(hits: list[Hit], max_per_document: int = MAX_PER_DOCUMENT) -> list[Hit]:
    """Drop near-identical passages (e.g. the same paragraph repeated on every page) and cap how many passages
    one document contributes, so one long document cannot crowd out other evidence. Keeps the given order."""
    kept: list[Hit] = []
    shingles: list[set[tuple[str, ...]]] = []
    per_doc: dict[UUID, int] = {}
    for h in hits:
        sh = _shingles(h.text)
        if any(_jaccard(sh, other) >= NEAR_DUPLICATE for other in shingles):
            continue
        if per_doc.get(h.document_id, 0) >= max_per_document:
            continue
        kept.append(h)
        shingles.append(sh)
        per_doc[h.document_id] = per_doc.get(h.document_id, 0) + 1
    return kept


def _shingles(text: str, n: int = 3) -> set[tuple[str, ...]]:
    words = re.findall(r"\w+", text.lower())
    return {tuple(words[i:i + n]) for i in range(max(1, len(words) - n + 1))}


def _jaccard(a: set, b: set) -> float:
    return len(a & b) / len(a | b) if a and b else 0.0


def _attach_details(cur: psycopg.Cursor, org: UUID, hits: list[Hit]) -> None:
    if not hits:
        return
    cur.execute(
        """SELECT c.id, c.document_id, d.file_name, d.document_type, c.chunk_index, c.page_number,
                  c.section_title, c.chunk_text
           FROM document_chunks c JOIN documents d ON d.id = c.document_id
           WHERE c.organization_id = %(org)s AND d.organization_id = %(org)s AND c.id = ANY(%(ids)s)""",
        {"org": org, "ids": [h.chunk_id for h in hits]},
    )
    rows = {r[0]: r for r in cur.fetchall()}
    for h in hits:
        r = rows[h.chunk_id]
        h.document_id, h.file_name, h.document_type, h.chunk_index, h.page_number, h.section_title, h.text = r[1:]
